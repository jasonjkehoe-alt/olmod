// Dec30 HUD harness: F3 duplicate gates + FPS raised
// fixed-label + solid/window-only transparency (arms
// update) + boss health bar.
// Bad control = live 17FA2E05 (must FAIL: centre FPS,
// ungated duplicates, hard flood-key scrape, no boss
// bar). Jason Dec30: F3 HUD clutter duplicates, FPS
// centre-screen, transparency scraped/arms, boss
// progress visible with revive reset to 20.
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
  // --- FPS stock spot raised, label fixed (arms) ---
  float[] fp=Call(a,H,"FpsPos",0f,200f) as float[];
  Check("fps.raisedfixed",fp!=null&&
   Math.Abs(fp[0]-(-52f))<0.01f&&
   Math.Abs(fp[1]-116f)<0.01f,
   "FpsPos(0,200)="+(fp==null?"null":
   fp[0]+","+fp[1])+" want -52,116 (left label, y-84 arms2)");
  Check("fps.notopright",fp!=null&&fp[0]<0f,
   "not clipped top-right spot");
  // --- duplicate gates exist ---
  foreach(string g in new[]{"DrawIndicatorsGate",
    "DrawFpsGate","DrawHitsGate","DrawMiniBackdropGate",
    "DrawMiniDigitsGate","DrawMiniSpriteGate",
    "DrawBannerBarGate","DrawBannerTextGate",
    "DrawPrimaryGate","DrawSecondaryGate",
    "DrawArmorGate","DrawEnergyGate",
    "DrawReticleGate"})
   Check("gate."+g,Has(a,H,g),"transpiler gate present");
  // F3 off = stock stands; on = duplicates hidden.
  Check("suppress.off",EqB(Call(a,H,"SuppressStock",
   false,true,true,9f,false),false),
   "disabled: stock whole");
  Check("suppress.closed",EqB(Call(a,H,"SuppressStock",
   true,true,false,0f,false),false),
   "closed frame0: stock whole");
  Check("suppress.on",EqB(Call(a,H,"SuppressStock",
   true,true,true,9f,false),true),
   "open: duplicates hidden");
  Check("suppress.unbound",EqB(Call(a,H,"SuppressStock",
   true,false,true,9f,false),false),
   "non-D3 level: stock whole");
  Check("suppress.failopen",EqB(Call(a,H,"SuppressStock",
   true,true,true,9f,true),false),
   "failed: stock stands");
  // --- rapidfire preserved ---
  Check("rapid.half",Near(Call(a,H,"RapidFrac",5f,10f),
   0.5f),"overdrive timer fraction");
  Check("rapid.off",Near(Call(a,H,"RapidFrac",0f,10f),
   0f),"no timer, no bar");
  // --- binary backdrop test (arms: solid art) ---
  Check("matte.housing0",Near(Call(a,H,"MatteAlpha",
   0,0),0f),"backdrop dist0 alpha0");
  Check("matte.housingmid",Near(Call(a,H,"MatteAlpha",
   32,0),1f),"housing dist32 solid");
  Check("matte.housing1",Near(Call(a,H,"MatteAlpha",
   56,0),1f),"housing dist56 alpha1");
  Check("matte.glowmid",Near(Call(a,H,"MatteAlpha",
   39,1),1f),"icon dist39 solid");
  Check("matte.glow1",Near(Call(a,H,"MatteAlpha",
   72,1),1f),"icon dist72 alpha1");
  // --- housing synthetic: enclosed window survives,
  // disconnected piece kept, speckle dropped, shadow
  // gradient soft ---
  {
   int w=40,h=40; Color[] px=new Color[w*h];
   for(int i=0;i<px.Length;i++)px[i]=C(33,41,49);
   // shadow gradient strip left edge x=0..5
   for(int y=0;y<h;y++)for(int x=0;x<6;x++)
    px[y*w+x]=C(33+x*8,41+x*8,49+x*8);
   // bright frame ring x/y 10..29 border
   for(int y=10;y<30;y++)for(int x=10;x<30;x++)
    if(x<13||x>26||y<13||y>26)px[y*w+x]=C(180,160,140);
   // window centre stays backdrop colour (enclosed)
   // disconnected hose piece 3x3 at (34,34)
   for(int y=33;y<36;y++)for(int x=33;x<36;x++)
    px[y*w+x]=C(200,180,160);
   px[2*w+37]=C(220,220,220); // speckle 1px
   object keyed=Call(a,H,"FloodKeyBackdrop",px,w,h,0);
   Check("housing.cornerkeyed",px[0].a<0.01f,
    "corner alpha="+px[0].a);
   Check("housing.windowgrey",
    Math.Abs(px[20*w+20].a-192f/255f)<0.01f,
    "enclosed window alpha="+px[20*w+20].a+
    " want 192/255 grey (solid frame, not clear)");
   Check("housing.framekept",px[11*w+20].a>0.99f,
    "frame alpha="+px[11*w+20].a);
   Check("housing.hosekept",px[34*w+34].a>0.99f,
    "disconnected 3x3 piece alpha="+px[34*w+34].a+
    " (old keep-largest scraped it)");
   Check("housing.speckledropped",px[2*w+37].a<0.01f,
    "1px speckle alpha="+px[2*w+37].a);
   float midA=px[20*w+3].a;
   Check("housing.shadowsolid",midA>0.99f,
    "shadow gradient alpha="+midA+" want solid (arms)");
   Check("housing.keyedcount",keyed is int&&(int)keyed>0,
    "keyed="+keyed);
  }
  // --- glow icon synthetic: dark body enclosed by
  // bright glow survives, glow fades soft ---
  {
   int w=40,h=40; Color[] px=new Color[w*h];
   for(int i=0;i<px.Length;i++)px[i]=C(0,0,0);
   for(int y=0;y<h;y++)for(int x=0;x<w;x++){
    int d=Math.Max(Math.Abs(x-20),Math.Abs(y-20));
    if(d<14)px[y*w+x]=C(0,0,Math.Min(255,(14-d)*24));
   }
   for(int y=17;y<24;y++)for(int x=17;x<24;x++)
    px[y*w+x]=C(10,10,10); // dark weapon body
   Call(a,H,"FloodKeyBackdrop",px,w,h,1);
   Check("icon.cornerkeyed",px[0].a<0.01f,
    "corner alpha="+px[0].a);
   Check("icon.bodykept",px[20*w+20].a>0.99f,
    "dark body alpha="+px[20*w+20].a);
   float glowA=px[20*w+8].a;
   Check("icon.glowsolid",glowA>0.99f,
    "glow gradient alpha="+glowA+" want solid (arms)");
  }
  // --- transparent RGB bleed ---
  {
   int w=8,h=8; Color[] px=new Color[w*h];
   for(int i=0;i<px.Length;i++)
    px[i]=new Color(0f,0f,0f,0f);
   px[4*w+4]=new Color(1f,0f,0f,1f);
   object filled=Call(a,H,"BleedTransparentRgb",px,w,h);
   Check("bleed.neighbour",px[4*w+5].a<0.01f&&
    px[4*w+5].r>0.99f,
    "transparent texel RGB bled red, alpha stays 0");
   Check("bleed.count",filled is int&&(int)filled>0,
    "filled="+filled);
  }
  // --- boss bar rect: top-centre, not centre/right ---
  float[] br=Call(a,H,"BossBarRect",1920f,1080f)
   as float[];
  Check("bossbar.rect",br!=null&&
   Math.Abs(br[2]-691.2f)<1f&&
   Math.Abs(br[0]-(960f-345.6f))<1f&&
   br[1]<162f&&br[1]>40f,
   "rect="+(br==null?"null":string.Join(",",
   Array.ConvertAll(br,v=>v.ToString("0"))))+
   " top-centre");
  // --- boss bar state ---
  Check("boss.idlehidden",EqB(Call(a,R,
   "BossBarVisible",0,0,6000f),false),
   "never woken: hidden");
  Check("boss.intro",EqB(Call(a,R,"BossBarVisible",
   1,0,6000f),true),"intro: visible");
  Check("boss.combat",EqB(Call(a,R,"BossBarVisible",
   2,0,3000f),true),"combat: visible");
  Check("boss.revive",EqB(Call(a,R,"BossBarVisible",
   3,1,20f),true),"revive phase: visible");
  Check("boss.deathanim",EqB(Call(a,R,"BossBarVisible",
   4,1,0f),false),"fake/final death: hidden");
  Check("boss.corpse",EqB(Call(a,R,"BossBarVisible",
   2,2,100f),false),"death stage corpse: hidden");
  Check("boss.dead",EqB(Call(a,R,"BossBarVisible",
   2,0,0f),false),"shields0: hidden");
  Check("boss.maxinitial",Near(Call(a,R,"BossBarMax",
   2,6000f),6000f),"combat max=initial 6000");
  Check("boss.maxrevive",Near(Call(a,R,"BossBarMax",
   3,6000f),20f),
   "revive max resets to 20, not stale 6000");
  Check("boss.fraccombat",Near(Call(a,R,"BossBarFrac",
   2,3000f,6000f),0.5f),"3000/6000=.5");
  Check("boss.fracrevivefull",Near(Call(a,R,
   "BossBarFrac",3,20f,6000f),1f),
   "revived 20/20 full bar");
  Check("boss.fracrevivehalf",Near(Call(a,R,
   "BossBarFrac",3,10f,6000f),0.5f),
   "revive damage 10/20=.5");
  Check("boss.fracclamp",Near(Call(a,R,"BossBarFrac",
   2,9000f,6000f),1f),"over-max clamps");
  Check("boss.snapshot",Has(a,R,"BossBarSnapshot"),
   "live snapshot present");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
