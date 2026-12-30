// Dec30 HUD solid-frame harness: framing 100% solid,
// inner window grey translucent 192/255 (NOT clear),
// exterior-only transparency, exact-colour housing mask.
// Bad control = live 788E0C5F (Jason photo 6825: clear
// window, ragged frame holes/black speckle from the
// <=8/255 mask eating quantized frame shadow).
using System;
using System.IO;
using System.Reflection;
using UnityEngine;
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
 static Color C(int r,int g,int b){
  return new Color(r/255f,g/255f,b/255f,1f); }
 static void Main(string[] args){
  string dir=Path.GetDirectoryName(
   Path.GetFullPath(args[0]));
  AppDomain.CurrentDomain.AssemblyResolve+=
   delegate(object s,ResolveEventArgs e){
    string p=Path.Combine(dir,
     new AssemblyName(e.Name).Name+".dll");
    return File.Exists(p)?Assembly.LoadFrom(p):null;};
  Assembly a=Assembly.LoadFrom(args[0]);
  string H="GameMod.D3Hud";
  // --- mask test: housing exact only, icon <=8 ---
  Check("matte.housing0",Near(Call(a,H,"MatteAlpha",0,0),0f),
   "exact backdrop candidate");
  Check("matte.housing8",Near(Call(a,H,"MatteAlpha",8,0),1f),
   "dist8 frame shadow SOLID (788 ate it)");
  Check("matte.housing1",Near(Call(a,H,"MatteAlpha",1,0),1f),
   "dist1 solid");
  Check("matte.icon8",Near(Call(a,H,"MatteAlpha",8,1),0f),
   "icon black surround transparent");
  Check("alpha.settled",Near(Call(a,H,"PanelAlpha",1f),1f),
   "panel solid settled");
  // --- synthetic housing shaped like real art ---
  {
   int w=48,h=48; Color[] px=new Color[w*h];
   for(int i=0;i<px.Length;i++)px[i]=C(33,41,49);
   // frame band x/y 8..39, thickness 6, bright art;
   // outer edge dist8 shadow (33,33,41) touching
   // exterior, inner edge dist8 (41,49,57) touching
   // window: both must stay SOLID.
   for(int y=8;y<40;y++)for(int x=8;x<40;x++){
    if(x>=14&&x<34&&y>=14&&y<34)continue; // window
    px[y*w+x]=C(170,150,130);
    if(x==8||x==39||y==8||y==39)px[y*w+x]=C(33,33,41);
    if(x==13||x==34||y==13||y==34)px[y*w+x]=C(41,49,57);
   }
   px[11*w+24]=C(33,41,49); // enclosed exact shadow dot
   for(int y=42;y<45;y++)for(int x=42;x<45;x++)
    px[y*w+x]=C(200,180,160); // disconnected hose piece
   px[2*w+45]=C(220,220,220); // exterior speckle
   object keyed=Call(a,H,"FloodKeyBackdrop",px,w,h,0);
   int transp=0,partial=0,solid=0; bool winUniform=true;
   foreach(Color c in px){
    if(c.a<0.01f)transp++;
    else if(c.a>0.99f)solid++;
    else { partial++;
     if(Math.Abs(c.a-192f/255f)>=0.01f)winUniform=false; } }
   Check("housing.exteriorclear",px[0].a<0.01f&&px[47].a<0.01f,
    "outside silhouette transparent");
   Check("housing.windowgrey",
    Math.Abs(px[24*w+24].a-192f/255f)<0.01f,
    "window alpha="+px[24*w+24].a+
    " want 192/255 grey, NOT clear (788=0)");
   Check("housing.windowrgb",
    Math.Abs(px[24*w+24].r-33f/255f)<0.01f&&
    Math.Abs(px[24*w+24].b-49f/255f)<0.01f,
    "window grey RGB kept");
   Check("housing.outeredgesolid",px[24*w+8].a>0.99f,
    "dist8 outer frame edge alpha="+px[24*w+8].a);
   Check("housing.inneredgesolid",px[24*w+13].a>0.99f,
    "dist8 inner frame edge alpha="+px[24*w+13].a);
   Check("housing.framesolid",px[11*w+20].a>0.99f,
    "frame alpha="+px[11*w+20].a);
   Check("housing.shadowdotsolid",px[11*w+24].a>0.99f,
    "enclosed exact shadow dot alpha="+px[11*w+24].a);
   Check("housing.hosesolid",px[43*w+43].a>0.99f,
    "disconnected hose alpha="+px[43*w+43].a);
   Check("housing.speckledropped",px[2*w+45].a<0.01f,
    "exterior speckle alpha="+px[2*w+45].a);
   Check("housing.partialwindowonly",
    partial==400&&winUniform,
    "partial px="+partial+" uniform192="+winUniform+
    " want 400 window only, framing 0 partial");
   Check("housing.counts",keyed is int&&(int)keyed==transp&&
    transp+partial+solid==w*h,
    "keyed="+keyed+" transp="+transp+" solid="+solid);
  }
  // --- FPS/gates/boss regression (unchanged) ---
  float[] fp=Call(a,H,"FpsPos",0f,200f) as float[];
  Check("fps.pos",fp!=null&&Math.Abs(fp[0]+52f)<0.01f&&
   Math.Abs(fp[1]-116f)<0.01f,"FPS fixed label above burn 0");
  Check("burn.zero",Call(a,H,"BurnCharge",false,0f,0f) is int&&
   (int)Call(a,H,"BurnCharge",false,0f,0f)==0,"red 0 identity");
  Type ty=a.GetType(H);
  Check("gates.present",ty!=null&&
   ty.GetMethod("DrawIndicatorsGate",BindingFlags.Public|
    BindingFlags.NonPublic|BindingFlags.Static)!=null&&
   ty.GetMethod("DrawFpsGate",BindingFlags.Public|
    BindingFlags.NonPublic|BindingFlags.Static)!=null,
   "duplicate-HUD gates present");
  float[] br=Call(a,H,"BossBarRect",1920f,1080f) as float[];
  Check("bossbar.rect",br!=null&&br[1]>40f&&br[1]<162f,
   "boss bar top-centre");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
