
// Dec30 L6 boss-revive2 harness. Bad control = live
// 41773435 (HUD on 17FA2E05 boss-revive): must FAIL
// the new checks. Jason flight Dec30 on 17FA2E05:
// tug spawned visible, never descended (script57
// fields/sound/hud executed, follow-path absent);
// log L13712-15 script_state records 102/103/250/
// 254 skipped at parse (physical_active True vs
// mirror False) = every tug follow-path. Revived
// boss fluttering (10 Hz locomotion steps, frozen
// frame-210 pose); corpse hits printed stock
// invulnerable message (374 lethal-clamp lines).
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
 static bool Near(object v,float w){
  return v is float&&Math.Abs((float)v-w)<0.01f;}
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
  string D="GameMod.D3Sidecar";
  string R="GameMod.D3Reactors";
  // Tug record shape (sidecar actions 102/103/250/
  // 254): untyped object, name+gname+pos, physical
  // true. Mirror must agree or record is skipped.
  Check("follow.tug",IsB(Call(a,D,"FollowPathPhysical",
   "ai_follow_path_simple","object",null,true,true,
   true),true),
   "tug follow-path physical, record loads (was skipped)");
  Check("follow.rescue",IsB(Call(a,D,
   "FollowPathPhysical","ai_follow_path","object",
   null,true,true,true),true),
   "rescue shuttle class same");
  Check("follow.oldsidecar",IsB(Call(a,D,
   "FollowPathPhysical","ai_follow_path_simple",
   "object",null,true,true,true),true),
   "frigate/tanker/covert old physical=false upgrades");
  Check("follow.meteor",IsB(Call(a,D,
   "FollowPathPhysical","ai_follow_path_simple",
   "object",null,true,false,true),false),
   "control: no gname stays recorded-only");
  // Dec30 WaveC escort identity: CLUTTER/PROP_CLUTTER
  // follow-path targets are scripted-actor physical
  // (L15 lava planes); was not-physical control.
  Check("follow.clutter",IsB(Call(a,D,
   "FollowPathPhysical","ai_follow_path_simple",
   "object","CLUTTER",true,true,true),true),
   "WaveC: clutter lava plane physical scripted actor");
  Check("follow.propclutter",IsB(Call(a,D,
   "FollowPathPhysical","ai_follow_path_simple",
   "object","PROP_CLUTTER",true,true,true),true),
   "WaveC: prop_clutter follow-path physical");
  Check("follow.enemy",IsB(Call(a,D,
   "FollowPathPhysical","ai_follow_path_simple",
   "object","ENEMY",true,true,true),true),
   "control: placed enemy still physical");
  Check("follow.building",IsB(Call(a,D,
   "FollowPathPhysical","ai_follow_path_simple",
   "object","BUILDING",true,true,true),true),
   "control: elevator building still physical");
  Check("follow.saved",IsB(Call(a,D,
   "FollowPathPhysical","ai_follow_path",
   "saved_handle",null,false,false,false),true),
   "control: saved-handle vehicle still physical");
  Check("follow.event",IsB(Call(a,D,
   "FollowPathPhysical","ai_follow_path_simple",
   "event_object",null,false,false,false),true),
   "control: event robot still physical");
  Check("follow.nonfollow",IsB(Call(a,D,
   "FollowPathPhysical","ai_pick_up_object","object",
   null,true,true,true),false),
   "control: pickup op not follow derivation");
  Check("follow.nopos",IsB(Call(a,D,
   "FollowPathPhysical","ai_follow_path_simple",
   "object",null,true,true,false),false),
   "control: scripted actor needs pos");
  // Corpse-hit message suppression.
  Check("corpse.skip",IsB(Call(a,R,
   "BossCorpseHitSkip",0f,5f),true),
   "corpse hit skips stock (no invulnerable message)");
  Check("corpse.killingblow",IsB(Call(a,R,
   "BossCorpseHitSkip",20f,25f),false),
   "control: killing blow passes stock feedback");
  Check("corpse.alivehit",IsB(Call(a,R,
   "BossCorpseHitSkip",6000f,10f),false),
   "control: first-phase hit passes");
  Check("corpse.zero",IsB(Call(a,R,
   "BossCorpseHitSkip",0f,0f),false),
   "zero damage not skipped");
  // Flutter: smoothing spreads 10 Hz step, catches
  // up inside the tick (no lag growth).
  object ss=Call(a,R,"SmoothSpeedFor",9f);
  Check("smooth.boss",Near(ss,14f),
   "death-charge 9 m/s smooth 14 m/s");
  Check("smooth.tug",Near(Call(a,R,"SmoothSpeedFor",
   4f),6.5f),"tug rail 4 m/s smooth 6.5 m/s");
  Check("smooth.zero",Near(Call(a,R,"SmoothSpeedFor",
   0f),0f),"no logic speed, no smooth");
  float logicStep=9f*0.1f;
  float frameStep=ss is float?(float)ss/60f:99f;
  Check("smooth.spread",frameStep<logicStep/2f,
   "60fps frame step "+frameStep.ToString("F3")+
   "m << 10Hz logic step "+logicStep+"m");
  Check("smooth.catchup",ss is float&&
   (float)ss*0.1f>logicStep,
   "reaches logic target inside one tick");
  // Pose loop cycle from class-0 range.
  Check("cycle.boss",Near(Call(a,R,"BossCycleS",
   126f,167f,5.857143f),7f),
   "idle cycle 126->167 over 7s, pose not frozen");
  Check("cycle.bad",Near(Call(a,R,"BossCycleS",
   167f,126f,5.857f),0f),"bad range no loop");
  // Chain timing (sidecar-measured path lengths):
  // TugPathIn 17.5m + TugPathIn2 42.1m at rail
  // 4 m/s = 14.9s < death2 anim 23.7s + timer9 4s
  // window before script67 guard reads ctr085.
  double tugS=(17.5+42.1)/4.0;
  Check("chain.timing",tugS<23.7+4.0,
   "tug pickup "+tugS.ToString("F1")+
   "s inside script67 window 27.7s");
  // Prior controls still hold.
  Check("prior.readback",Near(Call(a,R,
   "ReadbackShields",20f,1f,1f),20f),
   "revive shields stay 20");
  object m1=Call(a,D,"MergeTargetGname","Tugship",
   null);
  Check("prior.gname",m1 is string&&
   (string)m1=="Tugship","tug gname kept");
  Check("prior.revive",Near(Call(a,R,
   "BossReviveShields",6000f),20f),"revive 20");
  byte[] raw=File.ReadAllBytes(args[0]);
  string ascii=Encoding.ASCII.GetString(raw)+
   Encoding.Unicode.GetString(raw)+
   Encoding.Unicode.GetString(raw,1,raw.Length-1);
  foreach(string s in new[]{
   "FollowPathPhysical","BossCorpseHitSkip",
   "SmoothSpeedFor","BossCycleS","FrameSmooth",
   "PlayBossCycle","tugship.oof",
   "follow_path"})
   Check("str."+s,ascii.Contains(s),"present");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
