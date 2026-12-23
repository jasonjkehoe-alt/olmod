using System;
using System.Reflection;
// Dec 22 2026 (Jason flight): Super Laser replaces Laser in
// the primary cycle. Sims inventory transitions against the
// shipped DLL's pure decisions. Bad control = live bundle DLL
// 330ece86 (cycle includes both Laser 0 and Super Laser 5).
class H {
  static int pass=0, fail=0;
  static void Check(string n, bool c){
    if(c){pass++;Console.WriteLine("PASS "+n);}
    else {fail++;Console.WriteLine("FAIL "+n);}
  }
  static object Call(Type t,string m,params object[] a){
    var mi=t.GetMethod(m,BindingFlags.Static|
      BindingFlags.NonPublic|BindingFlags.Public);
    if(mi==null) throw new MissingMethodException(m);
    return mi.Invoke(null,a);
  }
  static int Cycle(Type t,bool[] owned,int cur,bool prev){
    bool[] can=new bool[10];
    for(int i=0;i<10;i++) can[i]=owned[i];
    return (int)Call(t,"CycleNext",owned,can,cur,prev);
  }
  static bool[] Owned(params int[] idx){
    bool[] o=new bool[10];
    foreach(int i in idx) o[i]=true;
    return o;
  }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var t=asm.GetType("GameMod.PlayerWeapons");
    Check("type exists", t!=null);
    // Jason's flight inventory: Laser, Vauss, Super, Napalm.
    bool[] o=Owned(0,1,5,7);
    Check("next Napalm->Vauss skips Laser",
      Cycle(t,o,7,false)==1);
    Check("next Vauss->Super", Cycle(t,o,1,false)==5);
    Check("next Super->Napalm", Cycle(t,o,5,false)==7);
    Check("prev Vauss->Napalm skips Laser",
      Cycle(t,o,1,true)==7);
    Check("prev Super->Vauss", Cycle(t,o,5,true)==1);
    Check("prev Napalm->Super", Cycle(t,o,7,true)==5);
    // Full walk never lands on Laser while Super owned.
    int cur=7; bool landedLaser=false;
    for(int s=0;s<12;s++){ cur=Cycle(t,o,cur,false);
      if(cur==0) landedLaser=true; }
    Check("12-step walk never lands Laser", !landedLaser);
    cur=7; landedLaser=false;
    for(int s=0;s<12;s++){ cur=Cycle(t,o,cur,true);
      if(cur==0) landedLaser=true; }
    Check("12-step prev walk never lands Laser",
      !landedLaser);
    // Only Laser+Super: cycle stays on Super both ways.
    bool[] only=Owned(0,5);
    Check("only Laser+Super next stays Super",
      Cycle(t,only,5,false)==5);
    Check("only Laser+Super prev stays Super",
      Cycle(t,only,5,true)==5);
    // Legacy selected=Laser with Super owned: cycle leaves.
    Check("legacy Laser selected next leaves to Vauss",
      Cycle(t,o,0,false)==1);
    // No Super: Laser still in cycle (control unchanged).
    bool[] noSuper=Owned(0,1,7);
    Check("no Super next Napalm->Laser",
      Cycle(t,noSuper,7,false)==0);
    Check("no Super next Laser->Vauss",
      Cycle(t,noSuper,0,false)==1);
    // Super lost (thief steal): Laser returns to cycle.
    bool[] lost=Owned(0,1,7);
    Check("super lost Laser back in cycle",
      Cycle(t,lost,7,false)==0);
    // Other D3 slot pairs are distinct guns, NOT replaced:
    // Vauss(1)/MassDriver(6), EMD(8)/Omega(9) both cycle.
    bool[] vm=Owned(0,1,6);
    Check("Vauss->MassDriver both cycle",
      Cycle(t,vm,1,false)==6);
    Check("MassDriver->Laser wrap", Cycle(t,vm,6,false)==0);
    bool[] eo=Owned(0,8,9);
    Check("EMD->Omega both cycle", Cycle(t,eo,8,false)==9);
    Check("Omega->Laser wrap", Cycle(t,eo,9,false)==0);
    // Fallback (dry switch / thief stole selected).
    try{
      Check("fallback with Super is Super",
        (int)Call(t,"FallbackIdentity",o)==5);
      Check("fallback without Super is Laser",
        (int)Call(t,"FallbackIdentity",noSuper)==0);
      Check("promote Laser+Super selected to Super",
        (int)Call(t,"PromoteSelected",o,0)==5);
      Check("promote Laser no Super stays Laser",
        (int)Call(t,"PromoteSelected",noSuper,0)==0);
      Check("promote Vauss+Super stays Vauss",
        (int)Call(t,"PromoteSelected",o,1)==1);
    }catch(MissingMethodException ex){
      Check("fallback/promote helpers exist ("+ex.Message+")",
        false);
    }
    // Super grant selection: already-owned grant while the
    // weaker Laser is selected promotes to Super; other
    // selections stand; first grant auto-selects Super.
    Check("grant first selects Super",
      (int)Call(t,"SuperGrantSelect",false,1)==5);
    Check("grant owned, Laser selected -> Super",
      (int)Call(t,"SuperGrantSelect",true,0)==5);
    Check("grant owned, Vauss selected stands",
      (int)Call(t,"SuperGrantSelect",true,1)==1);
    Console.WriteLine("FAILS: "+fail+" PASSES: "+pass);
    Environment.Exit(fail==0?0:1);
  }
}
