// Dec29 bossdoor+windvisual harness. Bad control =
// live DLL ABD9FADE (yaw90 remap, fill door-plane,
// point-sample trigger, no wind visual/heal).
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
  return v is float&&Math.Abs((float)v-w)<0.01f; }
 static void Main(string[] args){
  Assembly a=Assembly.LoadFrom(args[0]);
  string C="GameMod.CircularDoorPatch";
  // No root remap any axis (object basis is truth).
  Check("door.remap.yaw0",Near(Call(a,C,
   "PropDoorRemapYawDeg",0),0f),"axis0 no yaw (was 90)");
  Check("door.remap.pitch1",Near(Call(a,C,
   "PropDoorRemapPitchDeg",1),0f),"axis1 no pitch");
  Check("door.remap.yaw2",Near(Call(a,C,
   "PropDoorRemapYawDeg",2),0f),"axis2 identity");
  // Fill permuted into model axes. BossDoor:
  // w=27.99 h=28.04 t=1.0 axis0 -> (1,28.04,27.99)
  Check("fill.axis0.x",Near(Call(a,C,
   "PropDoorFillSizeX",0,27.99f,28.04f,1f),1f),
   "normal thickness across");
  Check("fill.axis0.y",Near(Call(a,C,
   "PropDoorFillSizeY",0,27.99f,28.04f,1f),28.04f),
   "height up");
  Check("fill.axis0.z",Near(Call(a,C,
   "PropDoorFillSizeZ",0,27.99f,28.04f,1f),27.99f),
   "width along fwd (was 1m strip)");
  // Trapdoor hatch axis1 w=5.66 h=5.07 t=1 -> (5.66,1,5.07)
  Check("fill.axis1.y",Near(Call(a,C,
   "PropDoorFillSizeY",1,5.66f,5.07f,1f),1f),
   "hatch thickness vertical");
  Check("fill.axis1.z",Near(Call(a,C,
   "PropDoorFillSizeZ",1,5.66f,5.07f,1f),5.07f),
   "hatch depth");
  // XY door axis2 control unchanged.
  Check("fill.axis2.x",Near(Call(a,C,
   "PropDoorFillSizeX",2,8f,6f,1.4f),8f),"XY width");
  Check("fill.axis2.z",Near(Call(a,C,
   "PropDoorFillSizeZ",2,8f,6f,1.4f),1.4f),
   "XY thickness");
  // Swept trigger: segment jumps over sphere centre.
  // Prev (0,0,0) pos (8.1,0,0) root (4,0,0) r=3.5:
  // point samples miss (4.0/4.1), segment hits (0).
  string S="GameMod.D3WindCore";
  object dSq=Call(a,S,"SegmentPointDistSq",
   4f,0f,0f, 0f,0f,0f, 8.1f,0f,0f);
  Check("swept.windskip",dSq is float&&(float)dSq<12.25f,
   "segment through trigger sphere dSq="+dSq);
  object dSq2=Call(a,S,"SegmentPointDistSq",
   4f,5f,0f, 0f,0f,0f, 8.1f,0f,0f);
  Check("swept.miss",dSq2 is float&&(float)dSq2>12.25f,
   "offset path still misses dSq="+dSq2);
  object dSq3=Call(a,S,"SegmentPointDistSq",
   4f,0f,0f, 4f,0f,0f, 4f,0f,0f);
  Check("swept.degenerate",Near(dSq3,0f),
   "zero-length segment at root");
  // Wind visual tuning.
  string W="GameMod.D3WindCore";
  Check("windvis.rate.stock",Near(Call(a,W,
   "WindVisualRate",400f,27f),100f),
   "stock volume x0.25");
  Check("windvis.rate.cap",Near(Call(a,W,
   "WindVisualRate",672000f,31.5f),350f),
   "huge chamber capped");
  Check("windvis.rate.floor",Near(Call(a,W,
   "WindVisualRate",10f,0.9f),25f),"gentle floor");
  Check("windvis.speed.chute",Near(Call(a,W,
   "WindVisualSpeed",27f,25f),27f),"L6 chute speed");
  Check("windvis.speed.floor",Near(Call(a,W,
   "WindVisualSpeed",0.9f,10f),3f),"slow lift reads");
  Check("windvis.speed.cap",Near(Call(a,W,
   "WindVisualSpeed",40.5f,20f),30f),"steam capped");
  Check("windvis.speed.traverse",Near(Call(a,W,
   "WindVisualSpeed",0.9f,144f),24f),
   "L7 tall tube traverses in life cap");
  Check("wind.terminal30",Near(Call(a,W,
   "TerminalMs",30f),27f),"force unchanged");
  byte[] raw=File.ReadAllBytes(args[0]);
  string txt=Encoding.Unicode.GetString(raw)+
   Encoding.Unicode.GetString(raw,1,raw.Length-1);
  foreach(string s in new[]{"wind visual",
   "entity_trigger_box_windtunnel",
   "consumed cinematic","room wind restored",
   "fill layer=17 size="})
   Check("str."+s,txt.Contains(s),"present");
  Console.WriteLine("FAILS: "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
