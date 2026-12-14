using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
class H {
  static int pass=0, fail=0;
  static void Check(string n, bool c){ if(c){pass++;Console.WriteLine("PASS "+n);} else {fail++;Console.WriteLine("FAIL "+n);} }
  static object Parse(MethodInfo mi, string text, string tag, int segs, out string refusal){
    object[] a={text,tag,segs,null,null};
    object r=mi.Invoke(null,a);
    refusal=(string)a[4];
    return r;
  }
  static object Field(object o,string n){ return o.GetType().GetField(n).GetValue(o); }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var t=asm.GetType("GameMod.D3Sidecar");
    var mi=t.GetMethod("ParseAndValidate",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    string text=File.ReadAllText(args[1]);
    string tag=Regex.Match(text,"\"level_tag\":\\s*\"([^\"]+)\"").Groups[1].Value;
    int segs=int.Parse(Regex.Match(text,"\"sp_segment_count\":\\s*(\\d+)").Groups[1].Value);
    string refusal;
    object data=Parse(mi,text,tag,segs,out refusal);
    Check("converted sidecar parses", data!=null);
    if(data==null){ Console.WriteLine("refusal="+refusal); }
    else {
      var pw=(System.Collections.IList)Field(data,"PlayerWeapons");
      Check("10 player weapons", pw.Count==10);
      bool allBuilt=true; string kinds="";
      foreach(object rec in pw){
        if(!(bool)Field(rec,"FireBuilt")) allBuilt=false;
        kinds+=Field(rec,"FireKind")+",";
      }
      Check("all fire_built", allBuilt);
      Check("fire kinds", kinds=="volley,volley,volley,volley,charge_release,volley,zoom_release,volley,volley,electrical,");
      object gb=Field(data,"Gunboy");
      Check("gunboy present cap4 hp50", gb!=null && (int)Field(gb,"Cap")==4 && (int)Field(gb,"HitPoints")==50);
      object emd=pw[8];
      Check("emd homing parsed", (bool)Field(emd,"HasHoming") && (float)Field(emd,"HomingMaxDistM")==100f);
      object omega=pw[9];
      Check("omega electrical parsed", (float)Field(omega,"ElecRangeM")==10f && (float)Field(omega,"ElecDpsGeneric")==30f);
    }
    string badKind=text.Replace("\"kind\": \"electrical\"","\"kind\": \"bogus\"");
    Check("malformed fire kind refused whole", Parse(mi,badKind,tag,segs,out refusal)==null);
    string badGb=text.Replace("\"cap\": 4","\"cap\": 0");
    Check("malformed gunboy refused whole", Parse(mi,badGb,tag,segs,out refusal)==null);
    Console.WriteLine("RESULT PASS="+pass+" FAIL="+fail);
    Environment.Exit(fail==0?0:1);
  }
}
