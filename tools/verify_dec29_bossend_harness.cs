// Dec29 L6 boss-end harness. Bad control = live
// BFF8D478 (must FAIL: heal re-wakes corpse, stock hp
// floor absent, melee +4m pad, ranged 89m/no-LOS,
// movie_end once-per-level, matcen spawn spam).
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
 static bool T(object v){return v is bool&&(bool)v;}
 static bool F(object v){return v is bool&&!(bool)v;}
 static bool Near(object v,float w){
  return v is float&&Math.Abs((float)v-w)<0.01f;}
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
  // Heal gate: only living never-woken boss.
  Check("heal.idle",T(Call(a,R,"BossHealAllowed",
   0,0,-1f,6000f)),"idle living wakes");
  Check("heal.deathanim",F(Call(a,R,"BossHealAllowed",
   4,1,210f,0f)),"fake-death not idle");
  Check("heal.oldmode0death",F(Call(a,R,
   "BossHealAllowed",0,1,168.263f,0f)),
   "Jason frame168 corpse not re-woken");
  Check("heal.combat",F(Call(a,R,"BossHealAllowed",
   2,0,-1f,3000f)),"combat no heal");
  Check("heal.dead",F(Call(a,R,"BossHealAllowed",
   0,0,-1f,0f)),"shields0 no heal");
  // Stock hp floor / lethal clamp.
  Check("stockhp.floor",Near(Call(a,R,"BossStockHp",
   0f,true),1f),"guard boss hp floor 1");
  Check("stockhp.alive",Near(Call(a,R,"BossStockHp",
   20f,true),20f),"revive shields 20");
  Check("stockhp.control",Near(Call(a,R,"BossStockHp",
   0f,false),0f),"non-guard building stock-dies");
  Check("clamp.lethal",Near(Call(a,R,
   "BossClampLethalDamage",5f,10f),4f),
   "hp5 dmg10 -> 4, hp stays 1");
  Check("clamp.nonlethal",Near(Call(a,R,
   "BossClampLethalDamage",100f,10f),10f),
   "non-lethal untouched");
  Check("clamp.lowhp",Near(Call(a,R,
   "BossClampLethalDamage",0.5f,10f),0f),
   "hp<1 lethal -> 0 damage, shields recorded 0");
  Check("lethal.yes",T(Call(a,R,"BossLethalBlow",
   5f,5f)),"dmg==hp lethal");
  Check("lethal.no",F(Call(a,R,"BossLethalBlow",
   5f,4.9f)),"dmg<hp not lethal");
  // Damage at distance.
  Check("melee.10",T(Call(a,R,"BossMeleeHitAllowed",
   10f)),"melee at D3 range");
  Check("melee.13.9",F(Call(a,R,"BossMeleeHitAllowed",
   13.9f)),"Jason 13.9m melee hit rejected");
  Check("ranged.los50",T(Call(a,R,"BossRangedAllowed",
   50f,true)),"ranged 50m LOS");
  Check("ranged.89",F(Call(a,R,"BossRangedAllowed",
   89.3f,true)),"Jason 89.3m ranged rejected");
  Check("ranged.nolos",F(Call(a,R,"BossRangedAllowed",
   30f,false)),"through-wall ranged rejected");
  Check("ranged.melee",F(Call(a,R,"BossRangedAllowed",
   8f,true)),"close is melee not ranged");
  // Revive shields unchanged control.
  Check("revive.20",Near(Call(a,R,
   "BossReviveShields",6000f),20f),"min(20,initial)");
  // Matcen spawn counted only on advance.
  string M="GameMod.MatcenD3Consumer";
  Check("matcen.counted",T(Call(a,M,"SpawnCounted",
   5,4)),"total advanced counts");
  Check("matcen.spam",F(Call(a,M,"SpawnCounted",
   4,4)),"blocked retry at cap not counted/logged");
  // Recurring movie_end (script68 ctr==1 end_level).
  try{
   Type storeTy=a.GetType(
    "GameMod.ScriptStateCore+Store");
   Type actTy=a.GetType(
    "GameMod.D3Sidecar+ScriptStateActionRecord");
   object store=Activator.CreateInstance(storeTy);
   Type listTy=typeof(List<>).MakeGenericType(actTy);
   IList acts=(IList)Activator.CreateInstance(listTy);
   object act=Activator.CreateInstance(actTy);
   actTy.GetField("Route").SetValue(act,"movie_end");
   actTy.GetField("RootScript").SetValue(act,68);
   actTy.GetField("Script").SetValue(act,68);
   actTy.GetField("RootName").SetValue(act,"TugShip");
   actTy.GetField("ConsumerActive").SetValue(act,true);
   actTy.GetField("Op").SetValue(act,"end_level");
   acts.Add(act);
   object r1=Call(a,"GameMod.ScriptStateCore",
    "ScheduleMovieEnds",store,acts,"TugShip",0f,18f);
   Check("movieend.first",r1 is IList&&
    ((IList)r1).Count==1,"first cinematic schedules");
   object r2=Call(a,"GameMod.ScriptStateCore",
    "ScheduleMovieEnds",store,acts,"TugShip",1f,10f);
   Check("movieend.pendingdedupe",r2 is IList&&
    ((IList)r2).Count==0,"pending firing deduped");
   // Simulate due firing consumed.
   object pend=storeTy.GetField("MovieEndPending")
    .GetValue(store);
   pend.GetType().GetMethod("Remove").Invoke(pend,
    new object[]{68});
   object r3=Call(a,"GameMod.ScriptStateCore",
    "ScheduleMovieEnds",store,acts,"TugShip",20f,10f);
   Check("movieend.second",r3 is IList&&
    ((IList)r3).Count==1,
    "second cinematic reschedules (end_level)");
  }catch(Exception ex){
   Check("movieend.exception",false,ex); }
  byte[] raw=File.ReadAllBytes(args[0]);
  string txt=Encoding.Unicode.GetString(raw)+
   Encoding.Unicode.GetString(raw,1,raw.Length-1);
  foreach(string s in new[]{
   "lethal blow clamped","scripted actor",
   "ai_pick_up_object","los=clear","tugship.oof",
   "death stage"})
   Check("str."+s,txt.Contains(s),"present");
  Console.WriteLine("FAILS: "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
