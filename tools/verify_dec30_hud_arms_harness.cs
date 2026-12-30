// Dec30 HUD arms harness, updated Dec30 solid frame:
// solid framing, GREY translucent window (192/255, not
// clear), exact-colour housing mask, FPS fixed label.
// Bad control = live 788E0C5F (must FAIL: clear window,
// <=8 mask eating frame shadow). Jason Dec30 photo 6825.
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
 static bool Has(Assembly a,string t,string m){
  Type ty=a.GetType(t); if(ty==null)return false;
  return ty.GetMethod(m,BindingFlags.Public|
   BindingFlags.NonPublic|BindingFlags.Static)!=null; }
 static bool Near(object v,float w){
  return v is float&&Math.Abs((float)v-w)<0.01f; }
 static bool EqB(object v,bool w){
  return v is bool&&(bool)v==w; }
 static Color C(int r,int g,int b){
  return new Color(r/255f,g/255f,b/255f,1f); }
 static int Partial(Color[] px){
  int n=0; foreach(Color c in px)
   if(c.a>0.01f&&c.a<0.99f)n++; return n; }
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
  string R="GameMod.D3Reactors";
  // --- solid panel alpha (was 0.753 wash) ---
  Check("alpha.settled",Near(Call(a,H,"PanelAlpha",1f),1f),
   "PanelAlpha(1)="+Call(a,H,"PanelAlpha",1f)+" want 1 solid");
  Check("alpha.mid",Near(Call(a,H,"PanelAlpha",0.5f),0.5f),
   "ease only animates intro");
  Check("alpha.closed",Near(Call(a,H,"PanelAlpha",0f),0f),
   "closed alpha 0");
  // --- FPS: stock spot raised one line, label fixed ---
  float[] fp=Call(a,H,"FpsPos",0f,200f) as float[];
  Check("fps.pos",fp!=null&&
   Math.Abs(fp[0]-(-52f))<0.01f&&
   Math.Abs(fp[1]-116f)<0.01f,
   "FpsPos(0,200)="+(fp==null?"null":fp[0]+","+fp[1])+
   " want -52,116 (left label, stock y-84 arms2)");
  float[] fp2=Call(a,H,"FpsPos",0f,200f) as float[];
  Check("fps.labelfixed",fp!=null&&fp2!=null&&
   fp[0]==fp2[0]&&fp[0]<0f,
   "label x constant, digits extend right (LEFT align in gate)");
  Check("fps.notopright",fp!=null&&fp[0]>-100f&&fp[0]<0f,
   "not top-right clipped spot");
  // --- red zero identity: afterburner/burn charge ---
  Check("burn.lockedzero",
   Call(a,H,"BurnCharge",false,0f,0f) is int&&
   (int)Call(a,H,"BurnCharge",false,0f,0f)==0,
   "boost locked -> red 0 (Jason zero readout)");
  Check("burn.full",
   Call(a,H,"BurnCharge",true,0f,0f) is int&&
   (int)Call(a,H,"BurnCharge",true,0f,0f)==100,
   "boost unlocked, no heat -> 100");
  // --- binary matte test ---
  Check("matte.backdrop",Near(Call(a,H,"MatteAlpha",0,0),0f),
   "dist0 transparent");
  Check("matte.edge8housing",Near(Call(a,H,"MatteAlpha",8,0),1f),
   "housing dist8 frame shadow SOLID (exact only)");
  Check("matte.edge1housing",Near(Call(a,H,"MatteAlpha",1,0),1f),
   "housing dist1 solid");
  Check("matte.edge8icon",Near(Call(a,H,"MatteAlpha",8,1),0f),
   "icon dist8 black surround transparent");
  Check("matte.solid9",Near(Call(a,H,"MatteAlpha",9,0),1f),
   "dist9 solid (was ramp partial)");
  Check("matte.solid32",Near(Call(a,H,"MatteAlpha",32,0),1f),
   "dist32 solid (was 0.5 ghost)");
  Check("matte.glowsolid",Near(Call(a,H,"MatteAlpha",39,1),1f),
   "icon glow dist39 solid (was 0.5)");
  // --- housing synthetic: window transparent, frame solid ---
  {
   int w=40,h=40; Color[] px=new Color[w*h];
   for(int i=0;i<px.Length;i++)px[i]=C(33,41,49);
   for(int y=0;y<h;y++)for(int x=0;x<6;x++)
    px[y*w+x]=C(33+x*8,41+x*8,49+x*8);
   for(int y=10;y<30;y++)for(int x=10;x<30;x++)
    if(x<13||x>26||y<13||y>26)px[y*w+x]=C(180,160,140);
   for(int y=33;y<36;y++)for(int x=33;x<36;x++)
    px[y*w+x]=C(200,180,160);
   px[2*w+37]=C(220,220,220);
   object keyed=Call(a,H,"FloodKeyBackdrop",px,w,h,0);
   Check("housing.cornerkeyed",px[0].a<0.01f,
    "corner alpha="+px[0].a);
   Check("housing.windowgrey",
    Math.Abs(px[20*w+20].a-192f/255f)<0.01f,
    "enclosed window alpha="+px[20*w+20].a+
    " want 192/255 grey translucent, NOT clear");
   Check("housing.windowrgb",
    Math.Abs(px[20*w+20].r-33f/255f)<0.01f&&
    Math.Abs(px[20*w+20].g-41f/255f)<0.01f&&
    Math.Abs(px[20*w+20].b-49f/255f)<0.01f,
    "window grey RGB untouched");
   Check("housing.framesolid",px[11*w+20].a>0.99f,
    "frame alpha="+px[11*w+20].a);
   Check("housing.hosesolid",px[34*w+34].a>0.99f,
    "disconnected hose alpha="+px[34*w+34].a);
   Check("housing.shadowsolid",px[20*w+3].a>0.99f,
    "shadow gradient alpha="+px[20*w+3].a+" want solid");
   Check("housing.speckledropped",px[2*w+37].a<0.01f,
    "1px speckle alpha="+px[2*w+37].a);
   Check("housing.partialwindowonly",Partial(px)==196,
    "partial-alpha px="+Partial(px)+
    " want 196 = window interior only, framing none");
   Check("housing.keyedcount",keyed is int&&(int)keyed>0,
    "keyed="+keyed);
  }
  // --- icon synthetic: body+glow solid, surround clear ---
  {
   int w=40,h=40; Color[] px=new Color[w*h];
   for(int i=0;i<px.Length;i++)px[i]=C(0,0,0);
   for(int y=0;y<h;y++)for(int x=0;x<w;x++){
    int d=Math.Max(Math.Abs(x-20),Math.Abs(y-20));
    if(d<14)px[y*w+x]=C(0,0,Math.Min(255,(14-d)*24));
   }
   for(int y=17;y<24;y++)for(int x=17;x<24;x++)
    px[y*w+x]=C(10,10,10);
   Call(a,H,"FloodKeyBackdrop",px,w,h,1);
   Check("icon.cornerkeyed",px[0].a<0.01f,
    "corner alpha="+px[0].a);
   Check("icon.bodysolid",px[20*w+20].a>0.99f,
    "dark body alpha="+px[20*w+20].a);
   Check("icon.glowsolid",px[20*w+8].a>0.99f,
    "glow alpha="+px[20*w+8].a+" want solid");
   Check("icon.nopartial",Partial(px)==0,
    "partial-alpha px="+Partial(px)+" want 0 binary");
  }
  // --- duplicate gates + suppress regression ---
  foreach(string g in new[]{"DrawIndicatorsGate",
    "DrawFpsGate","DrawHitsGate","DrawMiniBackdropGate",
    "DrawMiniDigitsGate","DrawMiniSpriteGate",
    "DrawBannerBarGate","DrawBannerTextGate",
    "DrawPrimaryGate","DrawSecondaryGate",
    "DrawArmorGate","DrawEnergyGate",
    "DrawReticleGate"})
   Check("gate."+g,Has(a,H,g),"transpiler gate present");
  Check("suppress.off",EqB(Call(a,H,"SuppressStock",
   false,true,true,9f,false),false),"disabled: stock whole");
  Check("suppress.on",EqB(Call(a,H,"SuppressStock",
   true,true,true,9f,false),true),"open: duplicates hidden");
  Check("suppress.unbound",EqB(Call(a,H,"SuppressStock",
   true,false,true,9f,false),false),"non-D3: stock whole");
  // --- boss bar regression ---
  float[] br=Call(a,H,"BossBarRect",1920f,1080f) as float[];
  Check("bossbar.rect",br!=null&&
   Math.Abs(br[2]-691.2f)<1f&&br[1]<162f&&br[1]>40f,
   "top-centre bar");
  Check("boss.revive",EqB(Call(a,R,"BossBarVisible",
   3,1,20f),true),"revive phase visible");
  Check("boss.maxrevive",Near(Call(a,R,"BossBarMax",
   3,6000f),20f),"revive max 20 not stale 6000");
  Check("boss.dead",EqB(Call(a,R,"BossBarVisible",
   2,0,0f),false),"shields0 hidden");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
