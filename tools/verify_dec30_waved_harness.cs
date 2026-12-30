// Dec30 Wave D harness: emission gaps. Bad control live
// 6497007E must FAIL; staged must PASS.
using System; using System.IO; using System.Reflection;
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
  return v is float&&Math.Abs((float)v-w)<0.01f; }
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
  // gunpoint exact slot: Orbot battery0 gp_index[1],
  // battery2 mask bit 3 -> gp 5 (WBAT census)
  Check("gunpoint.slot",
   (int?)Call(a,"GameMod.BotWeapons",
    "ExactGunpointSlot",new int[]{1},0,9)==1&&
   (int?)Call(a,"GameMod.BotWeapons",
    "ExactGunpointSlot",
    new int[]{2,3,4,5,6,7,8},3,9)==5&&
   (int?)Call(a,"GameMod.BotWeapons",
    "ExactGunpointSlot",new int[]{1},5,9)==-1,
   "WBAT mask-bit -> GPNT slot");
  Check("gunpoint.log",str("exact gunpoints"),
   "GPNT fire_pos consumer");
  Check("gunpoint.parse",str("gunpoint_geometry"),
   "sidecar geometry parse");
  // turret rate: Lance rps .2, Hotshot mult 1 -> 72d/s;
  // Trainee .6 -> 43.2; absent -> 0 snap fallback
  Check("turret.rate",
   Near(Call(a,"GameMod.TurretAim","RateDegPerSec",
    0.2f,2),72f)&&
   Near(Call(a,"GameMod.TurretAim","RateDegPerSec",
    0.2f,0),43.2f)&&
   Near(Call(a,"GameMod.TurretAim","RateDegPerSec",
    0f,2),0f),"rps x Diff_ai_turret_speed");
  Check("turret.move",
   Near(Call(a,"GameMod.TurretAim","MoveAngleRate",
    0f,90f,72f,0.5f,false),36f)&&
   Near(Call(a,"GameMod.TurretAim","MoveAngleRate",
    170f,-170f,72f,0.25f,true),188f),
   "rate-limited, yaw wraps");
  // biased flight AImain band math
  Check("biased.below",
   Near(Call(a,"GameMod.EvaderDriver","BiasedFlightY",
    0f,0f,0.5f,2f,10f),0.5f),
   "ground: upward bias importance");
  Check("biased.above",
   Near(Call(a,"GameMod.EvaderDriver","BiasedFlightY",
    -1f,20f,0.5f,2f,10f),-2f),
   "above max: downward x4 after halve");
  Check("biased.inband",
   Near(Call(a,"GameMod.EvaderDriver","BiasedFlightY",
    1f,5f,0.5f,2f,10f),0.5f),"in band: halve only");
  // monitor routes + ai_goto + hangar + chain
  Check("monitor.rootroute",
   Has(a,"GameMod.ScriptedFaceSwaps",
    "OnScriptRootFired"),"collide/AIN root route");
  Check("monitor.log",str("script root "),
   "face swap root start log");
  Check("goto.matcenlog",
   str("ai_goto_object spawned"),
   "matcen-spawn goto binding");
  Check("goto.roomlog",str("ai_goto_room "),
   "goto room consumer");
  Check("hangar.gate",
   (bool?)Call(a,"GameMod.ForcefieldGates",
    "TimerGateKeepsDriver","timer",false)==true&&
   (bool?)Call(a,"GameMod.ForcefieldGates",
    "TimerGateKeepsDriver","timer",true)==false&&
   (bool?)Call(a,"GameMod.ForcefieldGates",
    "TimerGateKeepsDriver","pass",false)==false,
   "hangar timer driver kept till drop");
  Check("chain.batch",
   (string)Call(a,"GameMod.ScriptStateCore",
    "ChainCancelKey",3,"script004_timer2")
    =="3|script004_timer2",
   "chain cancel batch-scoped");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
