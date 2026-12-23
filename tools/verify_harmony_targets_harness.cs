using System; using System.IO; using System.Linq; using System.Reflection;
class V {
 static Assembly Resolve(object s, ResolveEventArgs e){
   string n=new AssemblyName(e.Name).Name;
   string[] dirs={@"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed",@"C:\Program Files (x86)\Steam\steamapps\common\Overload\olmod-0.5.14"};
   foreach(string d in dirs){ string p=Path.Combine(d,n+".dll"); if(File.Exists(p)) return Assembly.LoadFrom(p); }
   return null;
 }
 static int Main(string[] args){
   AppDomain.CurrentDomain.AssemblyResolve+=Resolve;
   Assembly.LoadFrom(@"C:\Program Files (x86)\Steam\steamapps\common\Overload\Overload_Data\Managed\Assembly-CSharp.dll");
   Assembly gm=Assembly.LoadFrom(args[0]);
   int total=0, fails=0;
   foreach(Type t in gm.GetTypes()){
     foreach(CustomAttributeData a in t.GetCustomAttributesData()){
       if(a.AttributeType.Name!="HarmonyPatch") continue;
       if(a.ConstructorArguments.Count<2) continue;
       Type target=a.ConstructorArguments[0].Value as Type;
       string method=a.ConstructorArguments[1].Value as string;
       if(target==null||method==null) continue;
       if(a.ConstructorArguments.Count>=3){
         string mt=a.ConstructorArguments[2].Value.ToString();
         if(mt=="Getter"||mt=="1") method="get_"+method;
         else if(mt=="Setter"||mt=="2") method="set_"+method;
         else if(mt=="Constructor"||mt=="3") method=".ctor";
       }
       total++;
       bool ok=false;
       for(Type c=target;c!=null&&!ok;c=c.BaseType)
         ok=c.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly).Any(m=>m.Name==method);
       if(!ok){ fails++; Console.WriteLine("UNDEFINED "+t.FullName+" -> "+target.FullName+"."+method); }
     }
   }
   Console.WriteLine("HARMONY TARGETS "+total+" FAILS "+fails);
   return fails==0?0:1;
 }
}
