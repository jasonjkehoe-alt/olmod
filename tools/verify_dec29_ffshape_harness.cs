// Dec29 forcefield shape + Builders trap harness.
// Bad control = live DLL AEF137AD (square bbox fields, no
// poly record, no anti-trap guard, no fade_move_player).
using System;
using System.Collections.Generic;
using System.Reflection;
class Harness {
 static int fails;
 static void Check(string n,bool ok,object d){
  Console.WriteLine((ok?"PASS ":"FAIL ")+n+" "+d);
  if(!ok)fails++; }
 static MethodInfo M(Assembly a,string t,string m){
  Type ty=a.GetType(t); if(ty==null)return null;
  return ty.GetMethod(m,BindingFlags.Public|
   BindingFlags.NonPublic|BindingFlags.Static); }
 static object Call(Assembly a,string t,string m,
  params object[] args){
  MethodInfo mi=M(a,t,m); if(mi==null)return null;
  try{return mi.Invoke(null,args);}
  catch(Exception ex){Console.WriteLine("CALLFAIL "+
   t+"."+m+" "+ex.InnerException);return null;} }
 static void Main(string[] args){
  AppDomain.CurrentDomain.AssemblyResolve+=(o,e)=>{
   string name=new AssemblyName(e.Name).Name;
   string[] dirs={
    @"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",
    @"D:\dec29-ffshape-olmod-wt\GameMod",
    @"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14"};
   foreach(string d in dirs){
    string f=System.IO.Path.Combine(d,name+".dll");
    if(System.IO.File.Exists(f))
     return Assembly.LoadFrom(f); }
   return null; };
  Assembly a=Assembly.LoadFrom(args[0]);
  string F="GameMod.ForcefieldGates";
  MethodInfo ratio=M(a,F,"PolyAreaRatio");
  Check("shape.ratio.exists",ratio!=null,"poly area fn");
  if(ratio!=null){
   Type v3=ratio.GetParameters()[1].ParameterType;
   Func<float,float,float,object> V=(x,y,z)=>
    Activator.CreateInstance(v3,x,y,z);
   // Hexagon hoop (flat top/bottom, cut corners):
   // bbox 6.65x6.65, hull/bbox ~0.83 like BPuzz.
   Array hex=Array.CreateInstance(v3,6);
   float[][] hp={new float[]{-2.2f,3.3f,0},
    new float[]{2.2f,3.3f,0},new float[]{3.3f,0,0},
    new float[]{2.2f,-3.3f,0},new float[]{-2.2f,-3.3f,0},
    new float[]{-3.3f,0,0}};
   for(int i=0;i<6;i++)hex.SetValue(V(hp[i][0],hp[i][1],0),i);
   object r=Call(a,F,"PolyAreaRatio",hex,V(0,0,1));
   Check("shape.hex.notsquare",
    r is float&&(float)r>0.7f&&(float)r<0.9f,
    "hex ratio="+r);
   Array sq=Array.CreateInstance(v3,4);
   sq.SetValue(V(-3,3,0),0);sq.SetValue(V(3,3,0),1);
   sq.SetValue(V(3,-3,0),2);sq.SetValue(V(-3,-3,0),3);
   object r2=Call(a,F,"PolyAreaRatio",sq,V(0,0,1));
   Check("shape.square.ratio1",
    r2 is float&&Math.Abs((float)r2-1f)<0.01f,
    "square ratio="+r2);
   // Slab: hoop pair faces at z=-3.5 (normal -z) and
   // z=+3.5 (normal +z); player centre inside, player
   // beyond exit outside, player far lateral outside.
   object inside=Call(a,F,"PlayerInsideSlab",
    V(0,0,0),V(0,0,-3.5f),V(0,0,-1),V(0,0,3.5f),V(0,0,1),5f);
   object beyond=Call(a,F,"PlayerInsideSlab",
    V(0,0,6),V(0,0,-3.5f),V(0,0,-1),V(0,0,3.5f),V(0,0,1),5f);
   object lateral=Call(a,F,"PlayerInsideSlab",
    V(20,0,0),V(0,0,-3.5f),V(0,0,-1),V(0,0,3.5f),V(0,0,1),5f);
   Check("trap.slab.inside",
    inside is bool&&(bool)inside,"centre inside");
   Check("trap.slab.beyond",
    beyond is bool&&!(bool)beyond,"past exit outside");
   Check("trap.slab.lateral",
    lateral is bool&&!(bool)lateral,"far side outside");
   // Sealed: up ahead+behind, no down in range.
   Array up=Array.CreateInstance(v3,2);
   up.SetValue(V(0,0,5),0);up.SetValue(V(0,0,-5),1);
   Array none=Array.CreateInstance(v3,0);
   Array downNear=Array.CreateInstance(v3,1);
   downNear.SetValue(V(0,0,8),0);
   Array upSame=Array.CreateInstance(v3,2);
   upSame.SetValue(V(0,0,5),0);upSame.SetValue(V(1,0,6),1);
   object sealed1=Call(a,F,"IsSealedBetween",
    V(0,0,0),up,none,12f);
   object sealed2=Call(a,F,"IsSealedBetween",
    V(0,0,0),up,downNear,12f);
   object sealed3=Call(a,F,"IsSealedBetween",
    V(0,0,0),upSame,none,12f);
   Check("trap.sealed.opposite",
    sealed1 is bool&&(bool)sealed1,"up both sides sealed");
   Check("trap.sealed.downescape",
    sealed2 is bool&&!(bool)sealed2,"down in range escapes");
   Check("trap.sealed.sameside",
    sealed3 is bool&&!(bool)sealed3,"same-side ups not sealed");
  }
  object d1=Call(a,F,"ShouldDelayRaise","script",true);
  object d2=Call(a,F,"ShouldDelayRaise","script",false);
  object d3=Call(a,F,"ShouldDelayRaise","pass",true);
  Check("trap.delay.scriptinside",
   d1 is bool&&(bool)d1&&d2 is bool&&!(bool)d2&&
   d3 is bool&&!(bool)d3,"delay script+inside only");
  // Record carries poly; op whitelists carry fade.
  Type rec=a.GetType("GameMod.D3Sidecar+ForcefieldRecord");
  Check("shape.record.poly",
   rec!=null&&rec.GetField("Poly")!=null&&
   rec.GetField("Normal")!=null,"Poly/Normal fields");
  string all="";
  foreach(Type t in a.GetTypes()){
   foreach(FieldInfo fi in t.GetFields(
     BindingFlags.Public|BindingFlags.NonPublic|
     BindingFlags.Static)){
    if(fi.FieldType==typeof(HashSet<string>)){
     var set=(HashSet<string>)fi.GetValue(null);
     if(set!=null)all+=string.Join(",",set)+";"; } } }
  Check("trap.fade.whitelist",
   all.Contains("fade_move_player"),
   "fade_move_player in op sets");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
