// Dec 28 squeeze2 harness. Bad control: live F169AD8D.
using System; using System.IO; using System.Reflection; using System.Text;
class Harness {
 static int fails;
 static void Check(string n,bool ok,object d){Console.WriteLine((ok?"PASS ":"FAIL ")+n+" "+d); if(!ok)fails++;}
 static void Main(string[] args){
  byte[] bytes=File.ReadAllBytes(args[0]);
  
  string[] need={"scan skipped.","attr driver ","spawned by census"," managedGated="," tickMs avg="};
  foreach(string s in need){byte[] u=Encoding.Unicode.GetBytes(s); bool found=false;
   for(int i=0;i+u.Length<=bytes.Length;i++){bool m=true; for(int j=0;j<u.Length;j++) if(bytes[i+j]!=u[j]){m=false;break;} if(m){found=true;break;}}
   Check("str:"+s,found,s);}
  Assembly a=Assembly.LoadFrom(args[0]);
  Type lb=a.GetType("GameMod.LightBudget");
  Check("LightBudget type",lb!=null,"");
  if(lb!=null){MethodInfo m=lb.GetMethod("DecideLightGate",BindingFlags.Public|BindingFlags.Static);
   Check("gate near",(bool)m.Invoke(null,new object[]{true,100f,10f}),"100m");
   Check("gate far",!(bool)m.Invoke(null,new object[]{true,300f,10f}),"300m");
   Check("gate hysteresis",(bool)m.Invoke(null,new object[]{true,205f,10f}),"205m held");}
  Console.WriteLine("FAILS: "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
