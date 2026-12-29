using System;
using System.Reflection;
class H {
  static object Call(Type t,string n,params object[] a){
    foreach(var m in t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static)){
      if(m.Name!=n) continue;
      var ps=m.GetParameters(); if(ps.Length!=a.Length) continue;
      bool ok=true;
      for(int i=0;i<ps.Length;i++) if(!ps[i].ParameterType.IsInstanceOfType(a[i])) ok=false;
      if(ok) return m.Invoke(null,a);
    }
    return null;
  }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var fog=asm.GetType("GameMod.StaticFogMath");
    foreach(float d in new float[]{30,70,100,150,300,500,2000,4000})
      Console.WriteLine("Density "+d+" "+Call(fog,"Density",d));
    foreach(var pair in new[]{new float[]{300,6.3f},new float[]{300,60},new float[]{2000,60},new float[]{70,6}})
      Console.WriteLine("DensityRoom "+pair[0]+" "+pair[1]+" "+Call(fog,"Density",pair[0],pair[1]));
    var diff=asm.GetType("GameMod.D3Difficulty");
    for(int i=0;i<6;i++) Console.WriteLine("RobotDamageScalar "+i+" "+Call(diff,"RobotDamageScalar",i));
    // wake pure: find type containing PlacedWakeShouldHeal
    foreach(var t in asm.GetTypes()){
      var m=t.GetMethod("PlacedWakeShouldHeal",BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static,null,
        new Type[]{typeof(bool),typeof(bool),typeof(bool),typeof(bool),typeof(bool),typeof(bool),typeof(float),typeof(float),typeof(bool),typeof(float),typeof(bool)},null);
      if(m!=null){
        Console.WriteLine("WakeType "+t.FullName);
        Console.WriteLine("Wake sitting "+m.Invoke(null,new object[]{true,true,true,false,false,false,10f,63f,true,0f,false}));
        Console.WriteLine("Wake noMove "+m.Invoke(null,new object[]{true,true,true,false,false,false,10f,63f,true,0f,true}));
        Console.WriteLine("Wake far "+m.Invoke(null,new object[]{true,true,true,false,false,false,100f,63f,true,0f,false}));
      }
    }
  }
}
