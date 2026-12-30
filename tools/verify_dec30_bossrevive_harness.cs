// Dec30 L6 boss-revive harness. Bad control = live
// E3D99DB1 (must FAIL: revive shields 20 collapsed
// to hp floor 1 by absolute readback, lethal guard
// vs stale hp, extra.target_gname clobbered
// Tugship, heal wake compressed to 4s).
// Jason Dec30 flight anchors: REVIVED frame211
// shields20 -> shields 20->1 same tick -> death
// stage2 anim211->350, invulnerable waving, no
// combat; TugShip () no graft model at level start.
using System;
using System.Collections;
using System.Collections.Generic;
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
 static bool Near(object v,float w){
  return v is float&&Math.Abs((float)v-w)<0.01f;}
 static bool EqI(object v,int w){
  return v is int&&(int)v==w;}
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
  // Readback: fold hp DROP since last sync only.
  Check("readback.revivegap",Near(Call(a,R,
   "ReadbackShields",20f,1f,1f),20f),
   "revive shields20 over hp floor1 stays 20 (was 1)");
  Check("readback.normalhit",Near(Call(a,R,
   "ReadbackShields",20f,20f,15f),15f),
   "control: stock hit 20->15 folds");
  Check("readback.bigfight",Near(Call(a,R,
   "ReadbackShields",6000f,6000f,5149.691f),5149.691f),
   "control: first-phase damage folds");
  Check("readback.lethalclamp",Near(Call(a,R,
   "ReadbackShields",0f,20f,1f),0f),
   "lethal clamp shields0 stays 0");
  Check("readback.scriptraise",Near(Call(a,R,
   "ReadbackShields",500f,100f,100f),500f),
   "set_shields raise not eaten as damage");
  Check("readback.noheal",Near(Call(a,R,
   "ReadbackShields",20f,15f,20f),20f),
   "hp rise never raises shields");
  // Damage mode vs shields, not stale hp.
  Check("mode.revivedhit",EqI(Call(a,R,
   "BossDamageMode",1f,5f,20f),2),
   "revived: dmg5 vs hp1/shields20 manual non-lethal");
  Check("mode.secondkill",EqI(Call(a,R,
   "BossDamageMode",20f,25f,20f),1),
   "second kill dmg>=shields20 lethal clamp");
  Check("mode.exactkill",EqI(Call(a,R,
   "BossDamageMode",20f,20f,20f),1),
   "dmg==shields lethal");
  Check("mode.normalhit",EqI(Call(a,R,
   "BossDamageMode",3000f,10f,3000f),0),
   "control: first-phase hit stock pass");
  Check("mode.corpse",EqI(Call(a,R,
   "BossDamageMode",1f,5f,0f),1),
   "death-anim corpse hits clamp, shields stay 0");
  Check("mode.zero",EqI(Call(a,R,
   "BossDamageMode",1f,0f,20f),0),"zero damage pass");
  // Simulated revive sequence with helpers:
  // shields20, hp restored 20 by SyncFromStore,
  // hit5 -> hp15 readback15, hit25 -> lethal.
  object rb=Call(a,R,"ReadbackShields",20f,20f,15f);
  Check("seq.hit1",Near(rb,15f),"revived boss takes hit, 15 left");
  Check("seq.hit2lethal",EqI(Call(a,R,
   "BossDamageMode",15f,25f,15f),1),
   "then dies for real (stage2 only now)");
  // Heal wake duration = Dallas cinematic value.
  Check("heal.dur14",Near(Call(a,R,"HealWakeDur",14f),14f),
   "boss reveal 14s, rise at 8s door wait");
  Check("heal.durfallback",Near(Call(a,R,
   "HealWakeDur",0f),4f),"no duration -> 4s fallback");
  // Target gname merge: absent extra keeps Tugship.
  string D="GameMod.D3Sidecar";
  object m1=Call(a,D,"MergeTargetGname","Tugship",null);
  Check("gname.keep",m1 is string&&(string)m1=="Tugship",
   "absent extra.target_gname keeps Tugship (tug spawns)");
  object m2=Call(a,D,"MergeTargetGname","Tugship","");
  Check("gname.keepempty",m2 is string&&(string)m2=="Tugship",
   "empty extra keeps Tugship");
  object m3=Call(a,D,"MergeTargetGname","Old","Carrier");
  Check("gname.override",m3 is string&&(string)m3=="Carrier",
   "control: play_anim carrier still overrides");
  // Prior boss-end controls still hold.
  Check("stockhp.floor",Near(Call(a,R,"BossStockHp",
   0f,true),1f),"guard boss hp floor 1");
  Check("revive.20",Near(Call(a,R,
   "BossReviveShields",6000f),20f),"revive shields 20");
  Check("heal.deathanim",Call(a,R,"BossHealAllowed",
   4,1,210f,0f) is bool&&!(bool)Call(a,R,
   "BossHealAllowed",4,1,210f,0f),"corpse not re-woken");
  byte[] raw=File.ReadAllBytes(args[0]);
  string ascii=Encoding.ASCII.GetString(raw)+
   Encoding.Unicode.GetString(raw)+
   Encoding.Unicode.GetString(raw,1,raw.Length-1);
  foreach(string s in new[]{
   "ReadbackShields","BossDamageMode","HealWakeDur",
   "MergeTargetGname","tugship.oof"})
   Check("str."+s,ascii.Contains(s),"present");
  Console.WriteLine("FAILS: "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
