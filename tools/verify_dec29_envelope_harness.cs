// Dec29 envelope-ceiling harness. Pure decisions via
// reflection; bad control = live DLL ABD9FADE (must FAIL:
// no EnvelopeBarrier type at all).
using System;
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
 static bool T(object v){return v is bool&&(bool)v;}
 static bool F(object v){return v is bool&&!(bool)v;}
 static bool Eq(object v,int w){return v is int&&(int)v==w;}
 static void Main(string[] args){
  Assembly a=Assembly.LoadFrom(args[0]);
  string E="GameMod.EnvelopeBarrier";
  Check("barrier.type",a.GetType(E)!=null,
   "EnvelopeBarrier consumer present");
  Check("barrier.build.yes",T(Call(a,E,"ShouldBuild",98,5)),
   "98 deduped L4 polygons build");
  Check("barrier.build.none",F(Call(a,E,"ShouldBuild",0,5)),
   "absent section builds nothing (fail open)");
  Check("barrier.build.degenerate",
   F(Call(a,E,"ShouldBuild",3,2)),
   "2-vert record skipped");
  Check("barrier.tris.quad",Eq(Call(a,E,"TriangleCount",4),4),
   "quad = 2 tris x both windings");
  Check("barrier.tris.pent",Eq(Call(a,E,"TriangleCount",5),6),
   "pentagon = 3x2");
  Check("barrier.tris.degenerate",
   Eq(Call(a,E,"TriangleCount",2),0),"degenerate 0");
  object idx=Call(a,E,"BuildIndices",4);
  int[] ia=idx as int[];
  Check("barrier.indices.quad",
   ia!=null&&ia.Length==12&&ia[0]==0&&ia[1]==1&&ia[2]==2
   &&ia[3]==0&&ia[4]==2&&ia[5]==1
   &&ia[6]==0&&ia[7]==2&&ia[8]==3
   &&ia[9]==0&&ia[10]==3&&ia[11]==2,
   "fan both windings exact");
  object a1=Call(a,E,"FanSignedAreaXZ",
   0f,0f,10f,0f,10f,10f);
  object a2=Call(a,E,"FanSignedAreaXZ",
   0f,0f,10f,10f,10f,0f);
  Check("barrier.winding.opposite",
   a1 is float&&a2 is float
   &&Math.Abs((float)a1+(float)a2)<0.001f
   &&Math.Abs((float)a1)>1f,
   "mirrored winding signed areas cancel "+a1+" "+a2);
  // Layer + priorities are consts: read via reflection.
  Type ty=a.GetType(E);
  object layer=ty==null?null:ty.GetField("kBarrierLayer",
   BindingFlags.Public|BindingFlags.NonPublic|
   BindingFlags.Static).GetValue(null);
  Check("barrier.layer.level",Eq(layer,14),
   "layer 14 Level wall (ship/bot/GuideBot/proj/LOS)");
  string G="GameMod.D3OutsideWorldGuard";
  Check("guard.return.backstop",
   T(Call(a,G,"ShouldReturn",3.5f,10)),
   "bot envelope return still armed");
  Check("guard.return.inside",
   F(Call(a,G,"ShouldReturn",0.5f,10)),
   "inside bots untouched");
  string C="GameMod.CageCollision";
  Check("cage.type",a.GetType(C)!=null,
   "CageCollision still present (stacked hook)");
  Console.WriteLine("FAILS: "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
