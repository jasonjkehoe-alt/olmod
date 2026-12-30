// Dec30 Wave C harness: save/load + attach class.
// Bad control = live HUD 788E0C5F (must FAIL attach family,
// diversity, avoid, turret clamp-only, gunpoint muzzle,
// escort CLUTTER). Staged must PASS all.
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
  MethodInfo mi=null;
  foreach(MethodInfo c in ty.GetMethods(
   BindingFlags.Public|BindingFlags.NonPublic|
   BindingFlags.Static))
   if(c.Name==m&&c.GetParameters().Length==args.Length)
    mi=c;
  if(mi==null)return null;
  try{return mi.Invoke(null,args);}
  catch(Exception ex){Console.WriteLine("CALLFAIL "+
   t+"."+m+" "+ex.InnerException);return null;} }
 static bool Has(Assembly a,string t,string m){
  Type ty=a.GetType(t); if(ty==null)return false;
  return ty.GetMethod(m,BindingFlags.Public|
   BindingFlags.NonPublic|BindingFlags.Static)!=null; }
 static bool Near(object v,float w){
  return v is float&&Math.Abs((float)v-w)<0.001f; }
 static void Main(string[] args){
  string dir=Path.GetDirectoryName(
   Path.GetFullPath(args[0]));
  AppDomain.CurrentDomain.AssemblyResolve+=
   delegate(object s,ResolveEventArgs e){
    string p=Path.Combine(dir,
     new AssemblyName(e.Name).Name+".dll");
    return File.Exists(p)?Assembly.LoadFrom(p):null;};
  Assembly a=Assembly.LoadFrom(args[0]);
  byte[] dll=File.ReadAllBytes(args[0]);
  Func<string,bool> str=delegate(string s){
   byte[] b=System.Text.Encoding.Unicode.GetBytes(s);
   for(int i=0;i+b.Length<=dll.Length;i++){
    bool m=true;
    for(int j=0;j<b.Length;j++)
     if(dll[i+j]!=b[j]){m=false;break;}
    if(m)return true; }
   return false; };
  string SS="GameMod.ScriptState";
  // attach family
  Check("attach.quoted",
   (string)Call(a,SS,"QuotedArg",
    "\"seismicdisruptor\", 0, Object_handles[7], 1")
    =="seismicdisruptor","spawn gname from args");
  Check("attach.quotednull",
   Call(a,SS,"QuotedArg","Object_handles[0]")==null,
   "no quote -> null");
  Check("attach.arrived",
   Call(a,SS,"AttachArrived",5.9f,6f) is bool&&
   (bool)Call(a,SS,"AttachArrived",5.9f,6f)==true&&
   (bool)Call(a,SS,"AttachArrived",6.1f,6f)==false,
   "pickup parents only on arrival");
  Check("attach.tick",Has(a,SS,"TickAttachJobs"),
   "locomotion job tick exists");
  Check("attach.spawnlog",str("spawned+parented to"),
   "aAttachObject consumer");
  Check("attach.nodouble",str("no double spawn"),
   "save/load refire guard");
  Check("detach.log",str("wasParented="),
   "aUnAttachObject consumer");
  Check("pickup.loco",str("locomotion queued"),
   "pickup flies first, no teleport-parent");
  Check("land.log",str("ai_land_on_object"),
   "land consumer");
  Check("clear.log",str("ai_clear_goal"),
   "clear-goal consumer");
  // escort CLUTTER
  Check("escort.clutter",
   Call(a,"GameMod.D3Sidecar","FollowPathPhysical",
    "ai_follow_path","object","CLUTTER",true,true,true)
   is bool&&(bool)Call(a,"GameMod.D3Sidecar","FollowPathPhysical",
    "ai_follow_path","object","CLUTTER",true,true,true)
   ==true,"L15 lava CLUTTER follow-path physical");
  Check("escort.untyped",
   Call(a,"GameMod.D3Sidecar","FollowPathPhysical",
    "ai_follow_path","object",null,true,true,true)
   is bool&&(bool)Call(a,"GameMod.D3Sidecar","FollowPathPhysical",
    "ai_follow_path","object",null,true,true,true)
   ==true,"Covert/PrisonShip untyped physical");
  // speed diversity
  object o1=Call(a,"GameMod.D3BotSpeed",
   "DiversityFactor","RAS1",100f,50f,200f);
  object o2=Call(a,"GameMod.D3BotSpeed",
   "DiversityFactor","RAS1",100f,50f,200f);
  object o3=Call(a,"GameMod.D3BotSpeed",
   "DiversityFactor","RAS1",140f,50f,200f);
  float f1=o1 is float?(float)o1:-1f;
  float f2=o2 is float?(float)o2:-2f;
  float f3=o3 is float?(float)o3:-3f;
  Check("speed.divband",f1>=0.92f&&f1<=1.08f&&
   f3>=0.92f&&f3<=1.08f,"factors "+f1+","+f3+" in +-8%");
  Check("speed.divstable",f1==f2,
   "same instance same factor (save/load stable)");
  Check("speed.divdiffers",f1!=f3,
   "different instance differs");
  // avoid
  Check("avoid.weight",
   Near(Call(a,"GameMod.EvaderMotion","AvoidWeight",
    0f,4f),1f)&&
   Near(Call(a,"GameMod.EvaderMotion","AvoidWeight",
    4f,4f),0f)&&
   Near(Call(a,"GameMod.EvaderMotion","AvoidWeight",
    2f,4f),0.5f),"avoid weight law");
  // turret
  Check("turret.clamponly",str("ROOT-CLAMP-ONLY"),
   "Lance/cons missing nodes clamp base");
  Check("turret.speedmult",
   Near(Call(a,"GameMod.TurretAim","TurretSpeedMult",0),
    0.6f)||Near(Call(a,"GameMod.TurretAim",
    "TurretSpeedMult",0),0.7f)||
   Near(Call(a,"GameMod.TurretAim","TurretSpeedMult",0),
    1f),"Diff_ai_turret_speed table present");
  Check("turret.muzzle",Has(a,"GameMod.TurretAim",
   "MuzzleLocal"),"muzzle from pitch bounds");
  // gunpoint
  Check("gunpoint.muzzle",Has(a,"GameMod.RobotBodyGraft",
   "MuzzleLocal"),"graft-bounds fire_pos");
  // save/load no-double-bodies decision (existing, must
  // still pass on staged; bad control also passes these)
  Check("save.decideundressed",
   Call(a,"GameMod.D3LoadReconciler","DecideBody",
    false,true,false,false,false) is int&&(int)Call(a,"GameMod.D3LoadReconciler","DecideBody",
    false,true,false,false,false)==2,
   "undressed -> graft+latch");
  Check("save.decidedressed",
   Call(a,"GameMod.D3LoadReconciler","DecideBody",
    false,true,true,false,false) is int&&(int)Call(a,"GameMod.D3LoadReconciler","DecideBody",
    false,true,true,false,false)==1,
   "dressed -> latch only, no double body");
  Check("save.guidebot",
   Call(a,"GameMod.D3LoadReconciler","DecideBody",
    true,true,false,false,false) is int&&(int)Call(a,"GameMod.D3LoadReconciler","DecideBody",
    true,true,false,false,false)==0,"guidebot skipped");
  // HUD regression anchors (base e90777f preserved)
  Check("hud.anchor",str("transpiler gated"),
   "HUD base preserved");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
