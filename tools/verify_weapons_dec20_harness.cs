using System;
using System.Reflection;
class H {
  static int pass=0, fail=0;
  static void Check(string n, bool c){ if(c){pass++;Console.WriteLine("PASS "+n);} else {fail++;Console.WriteLine("FAIL "+n);} }
  static object Call(Type t,string m,params object[] a){
    var mi=t.GetMethod(m,BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    if(mi==null) return null;
    return mi.Invoke(null,a);
  }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var ps=asm.GetType("GameMod.PlayerSecondaries");
    var pw=asm.GetType("GameMod.PlayerWeapons");
    Check("types exist", ps!=null && pw!=null);
    object r=Call(ps,"SpawnConsumerKind","frag");
    Check("frag spawn consumer", r!=null && (bool)r);
    r=Call(ps,"SpawnConsumerKind","napalm_rocket");
    Check("napalm_rocket spawn consumer", r!=null && (bool)r);
    r=Call(ps,"SpawnConsumerKind","smart");
    Check("smart carrier pattern kept", r!=null && !(bool)r);
    r=Call(ps,"SpawnConsumerKind","dumbfire");
    Check("concussion no spawn consumer", r!=null && !(bool)r);
    r=Call(ps,"WallExplodeLayer",14);
    Check("wall layer explodes", r!=null && (bool)r);
    r=Call(ps,"WallExplodeLayer",11);
    Check("robot layer stock", r!=null && !(bool)r);
    r=Call(ps,"WallExplodeLayer",24);
    Check("forcefield layer stock", r!=null && !(bool)r);
    r=Call(pw,"ArcStrandOffset",0,0.06f);
    Check("arc core offset 0", r!=null && (float)r==0f);
    r=Call(pw,"ArcStrandOffset",1,0.06f);
    Check("arc halo offset", r!=null && Math.Abs((float)r-0.09f)<0.001f);
    Console.WriteLine("PASS="+pass+" FAIL="+fail);
    Environment.Exit(fail==0?0:1);
  }
}
