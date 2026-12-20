using System;
using System.Collections;
using System.Reflection;
class H {
  static int pass=0, fail=0;
  static void Check(string n, bool c){ if(c){pass++;Console.WriteLine("PASS "+n);} else {fail++;Console.WriteLine("FAIL "+n);} }
  static object Call(Type t,string m,params object[] a){
    var mi=t.GetMethod(m,BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    if(mi==null) return null;
    return mi.Invoke(null,a);
  }
  static bool B(object o){ return o!=null && (bool)o; }
  static float F(object o){ return o==null?-999f:(float)o; }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var t=asm.GetType("GameMod.D3Hud");
    Check("D3Hud type exists", t!=null);
    // toggle off = stock stands (no suppression)
    Check("disabled suppress=false", !B(Call(t,"SuppressStock",false,true,true,9f,false)));
    Check("enabled+bound+open suppress=true", B(Call(t,"SuppressStock",true,true,true,9f,false)));
    Check("unbound suppress=false", !B(Call(t,"SuppressStock",true,false,true,9f,false)));
    Check("failed suppress=false (fail open)", !B(Call(t,"SuppressStock",true,true,true,9f,true)));
    Check("closed frame0 panels hidden", !B(Call(t,"PanelsVisible",true,true,false,0f,false)));
    Check("final frame9 panels visible", B(Call(t,"PanelsVisible",true,true,true,9f,false)));
    // settle animation ends exactly final state in 2.0s
    float fr=0f; for(int i=0;i<40;i++) fr=F(Call(t,"FrameAdvance",fr,true,0.05f));
    Check("frame settles to 9 in 2s", Math.Abs(fr-9f)<0.001f);
    Check("settle ease 0 at start", Math.Abs(F(Call(t,"SettleEase",0f)))<0.001f);
    Check("settle ease 1 at final", Math.Abs(F(Call(t,"SettleEase",9f))-1f)<0.001f);
    float fr2=9f; for(int i=0;i<40;i++) fr2=F(Call(t,"FrameAdvance",fr2,false,0.05f));
    Check("close returns frame 0", Math.Abs(fr2)<0.001f);
    // live values
    Check("gauge fraction half", Math.Abs(F(Call(t,"GaugeFraction",50f,100f))-0.5f)<0.001f);
    Check("gauge fraction clamp >1", Math.Abs(F(Call(t,"GaugeFraction",162f,100f))-1f)<0.001f);
    Check("burn locked=0", (int)Call(t,"BurnCharge",false,0f,0f)==0);
    Check("burn full=100", (int)Call(t,"BurnCharge",true,0f,0f)==100);
    Check("burn half heat=50", (int)Call(t,"BurnCharge",true,2.5f,0f)==50);
    Check("burn overheat recovering=50", (int)Call(t,"BurnCharge",true,5f,2.5f)==50);
    // panel text like screenshot
    var lines=(IList)Call(t,"PanelLines","CONCUSSION 15");
    Check("concussion lines CONCUSSN/15", lines!=null && lines.Count==2 && (string)lines[0]=="CONCUSSN" && (string)lines[1]=="15");
    lines=(IList)Call(t,"PanelLines","SUPER LASER");
    Check("super laser lines", lines!=null && lines.Count==2 && (string)lines[0]=="SUPER" && (string)lines[1]=="LASER");
    Console.WriteLine("PASS="+pass+" FAIL="+fail);
    Environment.Exit(fail==0?0:1);
  }
}
