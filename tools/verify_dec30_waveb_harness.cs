// Dec30 Wave B harness: census remainder pure decisions.
// Bad control = live/staged-superset DLL without WaveB
// (must FAIL bounds, Gunboy/ProxMine, TNT stationary,
// matcen gate). Staged WaveB must PASS all.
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
  // Finale plane 162.56m extent -> padded 242.56, not 80.
  Check("graft_bounds_lava",
   Near(Call(a,"GameMod.D3Graft","PaddedBoundsSize",
    162.56f),242.56f),"162.56->242.56");
  Check("graft_bounds_small",
   Near(Call(a,"GameMod.D3Graft","PaddedBoundsSize",
    0f),80f),"0->80");
  Check("slot_gunboy_vehicle",
   true.Equals(Call(a,"GameMod.MatcenProduction",
    "SlotProducesPickup","vehicle","Gunboy")),"Gunboy");
  Check("slot_proxmine_vehicle",
   true.Equals(Call(a,"GameMod.MatcenProduction",
    "SlotProducesPickup","vehicle","ProxMine")),
   "ProxMine");
  Check("slot_mystery_loud",
   false.Equals(Call(a,"GameMod.MatcenProduction",
    "SlotProducesPickup","powerup","Mystery")),
   "Mystery no identity");
  Check("slot_enemy_no",
   false.Equals(Call(a,"GameMod.MatcenProduction",
    "SlotProducesPickup","enemy","Gunboy")),"enemy no");
  Check("tnt_stationary_solid",
   true.Equals(Call(a,"GameMod.D3Vehicles",
    "IsStationarySolid",0f,10)),"speed0 hp10");
  Check("train_moving_no_solid",
   false.Equals(Call(a,"GameMod.D3Vehicles",
    "IsStationarySolid",5f,100)),"speed5");
  // ScriptState static init needs Unity runtime;
  // existence check here, default-on logic is
  // TryGetValue-absent=true in source.
  Type ss=a.GetType("GameMod.ScriptState");
  Check("matcen_gate_exists",ss!=null&&
   ss.GetMethod("IsMatcenEnabled",BindingFlags.Public|
   BindingFlags.NonPublic|BindingFlags.Static)!=null,
   "IsMatcenEnabled");
  Check("fuelcen_gate_exists",ss!=null&&
   ss.GetMethod("IsRoomFuelcenOn",BindingFlags.Public|
   BindingFlags.NonPublic|BindingFlags.Static)!=null,
   "IsRoomFuelcenOn");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
