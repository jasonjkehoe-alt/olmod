using System;
using System.Reflection;
// Dec29 weapon museum poc-ensure verifier harness.
// Log truth: museum sidecar BOUND pickups=78, identities
// 72/78, but poc bundle never loaded (.sp has no poc
// prefab refs) -> MISS spec x16, missile grafted 0/28,
// HUD tex missing. Campaign control: poc already loaded
// by engine -> skip. Stock/unbound control: skip.
class H {
  static int fails=0;
  static object Call(Type t,string n,params object[] a){
    if(t==null) return null;
    foreach(var m in t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)){
      if(m.Name!=n) continue;
      var ps=m.GetParameters(); if(ps.Length!=a.Length) continue;
      bool ok=true;
      for(int i=0;i<ps.Length;i++)
        if(a[i]==null || !ps[i].ParameterType.IsInstanceOfType(a[i])) ok=false;
      if(ok) return m.Invoke(null,a);
    }
    return null;
  }
  static void Check(string name,object got,object want){
    bool ok = got!=null && got.ToString()==want.ToString();
    Console.WriteLine((ok?"PASS ":"FAIL ")+name+" got="+(got??"null")+" want="+want);
    if(!ok) fails++;
  }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var pp=asm.GetType("GameMod.PocPreload");
    Check("type PocPreload exists",pp!=null,true);
    // museum: bound, poc not loaded -> load
    Check("museum bound+no poc loads",Call(pp,"PocBundleDecision",true,false),"load");
    // campaign control: bound, poc loaded by engine -> skip
    Check("campaign bound+poc loaded skips",Call(pp,"PocBundleDecision",true,true),"skip-already-loaded");
    // stock addon control: unbound -> skip either way
    Check("unbound no poc skips",Call(pp,"PocBundleDecision",false,false),"skip-unbound");
    Check("unbound poc loaded skips",Call(pp,"PocBundleDecision",false,true),"skip-unbound");
    Check("platform windows",Call(pp,"PocPlatformDir","WindowsPlayer"),"windows");
    Check("platform osx",Call(pp,"PocPlatformDir","OSXPlayer"),"osx");
    Check("platform linux",Call(pp,"PocPlatformDir","LinuxPlayer"),"linux");
    // candidate paths: loose beside level, beside zip, deduped
    var paths=Call(pp,"PocCandidatePaths",
      @"C:\ProgramData\Revival\Overload\d3_weapon_museum.sp",
      @"C:\ProgramData\Revival\Overload\d3_weapon_museum.zip",
      "windows") as string[];
    Check("candidates deduped same root",paths!=null?paths.Length:-1,1);
    Check("candidate is loose poc",paths!=null&&paths.Length>0?paths[0]:"null",
      @"C:\ProgramData\Revival\Overload\poc\windows\poc");
    var paths2=Call(pp,"PocCandidatePaths",
      @"C:\Program Files (x86)\Steam\steamapps\common\Overload\DLC\d3_weapon_museum.sp",
      @"C:\ProgramData\Revival\Overload\d3_weapon_museum.zip",
      "windows") as string[];
    Check("candidates both roots",paths2!=null?paths2.Length:-1,2);
    Check("ensure method exists",pp!=null&&pp.GetMethod("EnsureBundleLoaded",
      BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)!=null,true);
    var patch=asm.GetType("GameMod.UserLevelLoader_PostLoadCleanup_PocEnsure");
    Check("patch class exists",patch!=null,true);
    Console.WriteLine("FAILS "+fails);
    Environment.Exit(fails==0?0:1);
  }
}
