// Dec29 triage bundles 2-6 harness. Bad control = live
// DLL ABD9FADE (no guard cache, no exception guards, no
// reserved drain, no splash, laser stock energy, loader
// order reversed/absent).
using System;
using System.Collections.Generic;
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
  return v is float&&Math.Abs((float)v-w)<0.001f; }
 static void Main(string[] args){
  AppDomain.CurrentDomain.AssemblyResolve+=(o,e)=>{
   string name=new AssemblyName(e.Name).Name;
   string[] dirs={
    @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
    @"D:\dec29-triage-olmod-wt\GameMod",
    @"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14"};
   foreach(string d in dirs){
    string f=System.IO.Path.Combine(d,name+".dll");
    if(System.IO.File.Exists(f))
     return Assembly.LoadFrom(f); }
   return null; };
  Assembly a=Assembly.LoadFrom(args[0]);
  string S="GameMod.ScriptState";
  // Bundle2 guard dedup/negative cache. Vector3 via
  // reflection-free: GuardDedupKey takes Vector3 from
  // UnityEngine; construct through the loaded type.
  Type v3=null;
  foreach(Assembly asm in AppDomain.CurrentDomain
      .GetAssemblies()){}
  // Resolve Vector3 from ScriptState method signature.
  Type st=a.GetType(S);
  MethodInfo gk=st==null?null:st.GetMethod(
   "GuardDedupKey",BindingFlags.Public|
   BindingFlags.NonPublic|BindingFlags.Static);
  Check("guard.key.exists",gk!=null,"dedup key fn");
  if(gk!=null){
   v3=gk.GetParameters()[1].ParameterType;
   object pos=Activator.CreateInstance(v3,1f,2f,3f);
   object pos2=Activator.CreateInstance(v3,1.04f,2f,3f);
   object pos3=Activator.CreateInstance(v3,9f,2f,3f);
   string k1=(string)gk.Invoke(null,
    new object[]{"CollectorsKey",pos});
   string k2=(string)gk.Invoke(null,
    new object[]{"CollectorsKey",pos2});
   string k3=(string)gk.Invoke(null,
    new object[]{"CollectorsKey",pos3});
   Check("guard.key.dedup96",k1==k2,
    "same name+pos collapses ("+k1+")");
   Check("guard.key.distinct",k1!=k3,
    "different pos distinct");
  }
  Check("guard.negative.window",
   Near(GetStaticFloat(a,S,"kGuardNegativeSeconds"),1f),
   "1s negative cache");
  object due=Call(a,S,"GuardRetryDue",5f,4.9f);
  object due2=Call(a,S,"GuardRetryDue",5f,5f);
  Check("guard.negative.due",
   due is bool&&!(bool)due&&due2 is bool&&(bool)due2,
   "retry only after window");
  var seen=new HashSet<int>();
  object n1=Call(a,S,"ObserveIsNew",7,false,seen);
  object n2=Call(a,S,"ObserveIsNew",7,false,seen);
  object n3=Call(a,S,"ObserveIsNew",7,true,seen);
  Check("observe.seen",
   n1 is bool&&(bool)n1&&n2 is bool&&!(bool)n2&&
   n3 is bool&&(bool)n3,
   "new once, restore reprocesses");
  // Bundle3 exception guards
  string C="GameMod.ClawAnimGuard";
  object sw1=Call(a,C,"ShouldSwallowDamagePrep",
   new ArgumentOutOfRangeException());
  object sw2=Call(a,C,"ShouldSwallowDamagePrep",
   new NullReferenceException());
  object sw3=Call(a,C,"ShouldSwallowDamagePrep",
   new InvalidOperationException());
  Check("exc.damageprep",
   sw1 is bool&&(bool)sw1&&sw2 is bool&&(bool)sw2&&
   sw3 is bool&&!(bool)sw3,
   "swallow AOOR/NRE only");
  Check("exc.charger.type",
   a.GetType("GameMod.ClawAnimGuard+ChargerPreparePatch")
    !=null&&
   a.GetType("GameMod.ClawAnimGuard+ChargerDonePatch")
    !=null&&
   a.GetType(
    "GameMod.ClawAnimGuard+PrepareForDamageRHPatch")
    !=null,"charger+damageprep patches present");
  // Bundle4 frame budget reserved drain
  string F="GameMod.D3FrameBudget";
  object allow=Call(a,F,"DrainAllowance",1);
  Check("budget.allowance",allow is int&&(int)allow==3,
   "target drain allowance 3/frame");
  object frames=Call(a,F,"DrainFramesReserved",49,1,3);
  Check("budget.reserved",
   frames is int&&(int)frames==17,
   "49 queued drains 17f even fresh-full (was 49f)");
  object framesVis=Call(a,F,"DrainFramesReserved",64,0,8);
  Check("budget.reserved.vis",
   framesVis is int&&(int)framesVis==8,
   "vis 64 drains 8f at 8/f");
  // Bundle5 splash + laser
  string P="GameMod.PlayerSecondaries";
  object sd=Call(a,P,"SplashDue",6.4f,19f,19f);
  object sd0=Call(a,P,"SplashDue",0f,150f,150f);
  object sdS=Call(a,P,"SplashDue",5.6f,0f,0f);
  Check("splash.due",
   sd is bool&&(bool)sd&&sd0 is bool&&!(bool)sd0&&
   sdS is bool&&!(bool)sdS,
   "Concussion due, zero-radius/zero-dmg not");
  Check("splash.damage",
   Near(Call(a,P,"SplashDamage",19f,1f),19f),
   "impact damage carried");
  string W="GameMod.PlayerWeapons";
  Check("laser.cost.nonquad",
   Near(Call(a,W,"LaserEnergyCost",0.15f,false,2f),0.15f),
   "Laser 0.15 not stock 0.4");
  Check("laser.cost.super",
   Near(Call(a,W,"LaserEnergyCost",0.25f,false,2f),0.25f),
   "Super 0.25");
  Check("laser.cost.quad",
   Near(Call(a,W,"LaserEnergyCost",0.15f,true,2f),0.3f),
   "quad 0.3 > non-quad (no inversion)");
  // Bundle6 loader order
  string D="GameMod.D3Sidecar";
  object ok=Call(a,D,"LoaderOrderOk",(object)new string[]{
   @"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC",
   @"C:\ProgramData\Revival\Overload"});
  object bad=Call(a,D,"LoaderOrderOk",(object)new string[]{
   @"C:\ProgramData\Revival\Overload",
   @"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC"});
  Check("loader.order",
   ok is bool&&(bool)ok&&bad is bool&&!(bool)bad,
   "Steam DLC before ProgramData");
  Check("loader.dirs",
   a.GetType(D)!=null&&a.GetType(D).GetMethod(
    "LoaderSearchDirs",BindingFlags.Public|
    BindingFlags.NonPublic|BindingFlags.Static)!=null,
   "unified search dirs fn");
  object tg=Call(a,"GameMod.ForcefieldGates",
   "ToggleNext",true);
  object tg2=Call(a,"GameMod.ForcefieldGates",
   "ToggleNext",false);
  Check("census.portal.toggle",
   tg is bool&&!(bool)tg&&tg2 is bool&&(bool)tg2,
   "portal render toggle flips");
  Console.WriteLine("FAILS: "+fails);
  Environment.Exit(fails==0?0:1);
 }
 static object GetStaticFloat(Assembly a,string t,
  string f){
  Type ty=a.GetType(t); if(ty==null)return null;
  FieldInfo fi=ty.GetField(f,BindingFlags.Public|
   BindingFlags.NonPublic|BindingFlags.Static);
  return fi==null?null:fi.GetValue(null); }
}
