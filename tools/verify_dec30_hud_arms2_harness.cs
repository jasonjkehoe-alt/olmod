// Dec30 HUD arms2 harness (contracted layout): frame-9 settled pose
// placed bottom-corner height-based, cockpitbar grey
// arc excluded, grey window only, FPS fixed above red
// zero, boss bar unchanged. Bad control = live
// 39E4732F (extended full-width assembly + arc).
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
  // --- assembly submodel set: arms in, glass out ---
  string[] yes={"left arm bottom","left arm top",
   "right arm bottom","right arm top",
   "left monitor housing","right monitor housing",
   "center gauge"};
  foreach(string n in yes)
   Check("asm.in."+n,Call(a,H,"IsAssemblySubmodel",n)
    is bool&&(bool)Call(a,H,"IsAssemblySubmodel",n),
    "solid assembly submodel");
  string[] no={"left glare","right glare","glare01",
   "glare02","monitor01","monitor03","dummy","viewer",
   "monitor06","cockpitbar"};
  foreach(string n in no)
   Check("asm.out."+n,Call(a,H,"IsAssemblySubmodel",n)
    is bool&&!(bool)Call(a,H,"IsAssemblySubmodel",n),
    "glass/monitor/dummy excluded, no partial alpha");
  // --- contracted layout (height-based bottom) ---
  // Housing left x .20H..54H y .68H..97H at any aspect.
  float[] al=Call(a,H,"SideAssemblyRect",true,1920f,
   1080f,1f) as float[];
  float[] ar=Call(a,H,"SideAssemblyRect",false,1920f,
   1080f,1f) as float[];
  Check("side.left",al!=null&&al[0]<-300f&&
   Math.Abs(al[1]-687f)<3f&&Math.Abs(al[2]-1102f)<3f,
   "left arm+housing texture runs off left edge, top .637H");
  Check("side.right",ar!=null&&ar[0]+ar[2]>1920f+300f&&
   Math.Abs(ar[1]-687f)<3f,
   "right arm+housing texture runs off right edge");
  float[] al0=Call(a,H,"SideAssemblyRect",true,1920f,
   1080f,0f) as float[];
  Check("side.settle",al0!=null&&al!=null&&
   al0[1]>al[1]+300f,"ease slides assembly up");
  float[] ag=Call(a,H,"GaugeAssemblyRect",1920f,1080f,
   1f) as float[];
  Check("gauge.rect",ag!=null&&
   Math.Abs(ag[0]+ag[2]/2f-960f)<2f&&
   Math.Abs(ag[1]+ag[3]/2f-841f)<3f,
   "gauge octagon centre unchanged cy .779H");
  float[] wl=Call(a,H,"WindowRect",true,1920f,1080f,1f)
   as float[];
  float[] wr=Call(a,H,"WindowRect",false,1920f,1080f,1f)
   as float[];
  Check("win.left",wl!=null&&Math.Abs(wl[0]-324f)<3f&&
   Math.Abs(wl[1]-791f)<3f&&Math.Abs(wl[2]-186f)<3f&&
   Math.Abs(wl[3]-186f)<3f,
   "LASER window bottom-left housing x .30H y .732H");
  Check("win.right",wr!=null&&
   Math.Abs(wr[0]-(1920f-324f-186f))<3f&&
   Math.Abs(wr[1]-791f)<3f,
   "CONCUSSN window mirrored bottom-right");
  Check("win.bottom",wl!=null&&wl[1]>0.70f*1080f&&
   wl[1]+wl[3]<0.92f*1080f,
   "windows in bottom band, not mid-screen");
  // Ultrawide: same H-based x, no stretch.
  float[] wlu=Call(a,H,"WindowRect",true,3440f,1440f,
   1f) as float[];
  float[] wru=Call(a,H,"WindowRect",false,3440f,1440f,
   1f) as float[];
  Check("win.ultrawide",wlu!=null&&wru!=null&&
   Math.Abs(wlu[0]-0.30f*1440f)<4f&&
   Math.Abs(wru[0]+wru[2]-(3440f-0.30f*1440f))<4f&&
   Math.Abs(wlu[2]-wlu[3])<2f,
   "height-based corners on ultrawide, square window");
  object part=Call(a,H,"AssemblyPart","cockpitbar");
  Check("part.arcout",part is int&&(int)part==-1,
   "cockpitbar grey arc excluded");
  object pl=Call(a,H,"AssemblyPart","left arm bottom");
  object pg=Call(a,H,"AssemblyPart","center gauge");
  Check("part.set",pl is int&&(int)pl==0&&
   pg is int&&(int)pg==2,"left part 0, gauge part 2");
  float[] ir=Call(a,H,"IconRectInWindow",wl,2.5f,1)
   as float[];
  Check("icon.inwindow",ir!=null&&wl!=null&&
   ir[0]>=wl[0]&&ir[0]+ir[2]<=wl[0]+wl[2]+1f&&
   ir[1]>wl[1]+wl[3]*0.25f&&
   ir[1]+ir[3]<=wl[1]+wl[3]+1f,
   "icon below label, inside grey window");
  // --- smooth upscale: solid interior, edge-only ramp ---
  {
   int w=16,h=16; Color[] px=new Color[w*h];
   for(int y=0;y<h;y++)for(int x=0;x<w;x++)
    px[y*w+x]=(x>=4&&x<12&&y>=4&&y<12)
     ?new Color(0.8f,0.6f,0.4f,1f)
     :new Color(0.8f,0.6f,0.4f,0f); // bled RGB
   Color[] up=Call(a,H,"SmoothUpscalePixels",px,w,h,3)
    as Color[];
   int solid=0,clear=0,partial=0;
   if(up!=null)foreach(Color c in up){
    if(c.a>0.99f)solid++;
    else if(c.a<0.01f)clear++;
    else partial++; }
   Check("smooth.dims",up!=null&&up.Length==48*48,
    "3x upscale dims");
   Check("smooth.interior",up!=null&&
    up[24*48+24].a>0.99f,"interior alpha 1 solid");
   Check("smooth.exterior",up!=null&&up[0].a<0.01f,
    "exterior transparent");
   Check("smooth.edgeonly",partial>0&&partial<400&&
    solid>400,"partial px="+partial+
    " edge ramp only, no ghosting");
  }
  // --- bin uv sampling ---
  {
   Color[] px=new Color[4];
   px[0]=new Color(1,0,0,1); px[1]=new Color(0,1,0,1);
   px[2]=new Color(0,0,1,1); px[3]=new Color(1,1,1,1);
   object c=Call(a,H,"SampleBinUv",px,2,2,0f,1f);
   Check("uv.sample",c is Color&&((Color)c).a>0.99f,
    "bin uv sample solid alpha");
  }
  // --- regressions: grey window, solid, FPS, gates ---
  Check("matte.housing8",Near(Call(a,H,"MatteAlpha",8,0),1f),
   "frame shadow solid (fallback sprite)");
  Check("alpha.settled",Near(Call(a,H,"PanelAlpha",1f),1f),
   "solid settled, no HUD_ALPHA wash");
  float[] fp=Call(a,H,"FpsPos",0f,200f) as float[];
  Check("fps.pos",fp!=null&&Math.Abs(fp[0]+52f)<0.01f&&
   Math.Abs(fp[1]-116f)<0.01f,
   "FPS label fixed x=-52, raise 84 above moved red 0");
  float[] fp2=Call(a,H,"FpsPos",0f,200f) as float[];
  Check("fps.stable",fp!=null&&fp2!=null&&fp[0]==fp2[0],
   "FPS label does not shake");
  Check("burn.zero",Call(a,H,"BurnCharge",false,0f,0f)
   is int&&(int)Call(a,H,"BurnCharge",false,0f,0f)==0,
   "red 0 identity");
  Type ty=a.GetType(H);
  Check("gates.present",ty!=null&&
   ty.GetMethod("DrawIndicatorsGate",BindingFlags.Public|
    BindingFlags.NonPublic|BindingFlags.Static)!=null&&
   ty.GetMethod("DrawFpsGate",BindingFlags.Public|
    BindingFlags.NonPublic|BindingFlags.Static)!=null&&
   ty.GetMethod("RasterizeAssembly",BindingFlags.Public|
    BindingFlags.NonPublic|BindingFlags.Static)!=null,
   "duplicate gates + mesh rasterizer present");
  float[] br=Call(a,H,"BossBarRect",1920f,1080f) as float[];
  Check("bossbar.rect",br!=null&&br[1]>40f&&br[1]<162f,
   "boss bar top-centre unchanged");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
