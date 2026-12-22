using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
class H {
  static int pass=0, fail=0;
  static void Check(string n, bool c){ if(c){pass++;Console.WriteLine("PASS "+n);} else {fail++;Console.WriteLine("FAIL "+n);} }
  static object Call(Type t,string m,params object[] a){
    var mi=t.GetMethod(m,BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    if(mi==null) return null;
    return mi.Invoke(null,a);
  }
  static float F(object o){ return o==null?-999f:Convert.ToSingle(o); }
  static float Field(object o,string n){
    if(o==null) return -999f;
    var f=o.GetType().GetField(n);
    return f==null?-999f:Convert.ToSingle(f.GetValue(o));
  }
  static string s_managed;
  static Assembly Resolve(object sender, ResolveEventArgs e){
    string name=new AssemblyName(e.Name).Name+".dll";
    string p=Path.Combine(s_managed,name);
    return File.Exists(p)?Assembly.LoadFrom(p):null;
  }
  static void Main(string[] args){
    s_managed=args[1];
    AppDomain.CurrentDomain.AssemblyResolve+=Resolve;
    Run(args[0]);
  }
  [MethodImpl(MethodImplOptions.NoInlining)]
  static void Run(string dll){
    var asm=Assembly.LoadFrom(dll);
    var t=asm.GetType("GameMod.NapalmStream");
    Check("NapalmStream type exists", t!=null);
    // SaturateTint: (0.5,0.5,0.5,0.45*val)
    object c1=Call(t,"SaturateTint",1f);
    Check("tint val1 rgb 0.5", Math.Abs(Field(c1,"r")-0.5f)<0.001f
      && Math.Abs(Field(c1,"g")-0.5f)<0.001f
      && Math.Abs(Field(c1,"b")-0.5f)<0.001f);
    Check("tint val1 alpha 0.45", Math.Abs(Field(c1,"a")-0.45f)<0.001f);
    object ch=Call(t,"SaturateTint",0.5f);
    Check("tint val0.5 alpha 0.225", Math.Abs(Field(ch,"a")-0.225f)<0.001f);
    object c0=Call(t,"SaturateTint",0f);
    Check("tint val0 alpha 0", Math.Abs(Field(c0,"a"))<0.001f);
    object cc=Call(t,"SaturateTint",2f);
    Check("tint val clamp alpha 0.45", Math.Abs(Field(cc,"a")-0.45f)<0.001f);
    // D3 spray alpha curve
    Check("spray alpha norm0=0.9", Math.Abs(F(Call(t,"SprayAlpha",0f))-0.9f)<0.001f);
    Check("spray alpha norm0.5=0.9", Math.Abs(F(Call(t,"SprayAlpha",0.5f))-0.9f)<0.001f);
    Check("spray alpha norm0.75=0.45", Math.Abs(F(Call(t,"SprayAlpha",0.75f))-0.45f)<0.001f);
    Check("spray alpha norm1=0", Math.Abs(F(Call(t,"SprayAlpha",1f)))<0.001f);
    Check("fade bucket norm0=0", (int)Call(t,"FadeBucket",0f)==0);
    Check("fade bucket norm1=8", (int)Call(t,"FadeBucket",1f)==8);
    Check("additive tint grey 0.9->0.45",
      Math.Abs(F(Call(t,"AdditiveTintGrey",0.9f))-0.45f)<0.001f);
    // SaturateInPlace touches Unity ECalls (Material/Shader)
    // which refuse offline; check signature via metadata only.
    var sat=t.GetMethod("SaturateInPlace",
      BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    Check("saturate exists returns bool", sat!=null
      && sat.ReturnType==typeof(bool));
    var add=t.GetMethod("AdditiveShader",
      BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    Check("donor AdditiveShader exists", add!=null);
    var donor=t.GetProperty("DonorName",
      BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    Check("donor DonorName exists", donor!=null);
    Console.WriteLine("PASS="+pass+" FAIL="+fail);
    Environment.Exit(fail==0?0:1);
  }
}
