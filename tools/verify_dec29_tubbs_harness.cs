using System;
using System.Reflection;
// Dec29 Tubbs charge verifier harness. Kinds: evader1
// melee3 meleehome6 nest7 getto9 stinger10.
// Tubbs log truth (L1, diff4): combat18 normal14.4
// accel4. D3 GET_TO_OBJ stop=false: charge goal is
// full 18 at any gap; old BrakingSpeed gave 8.14 at
// 7.3m gap-to-contact. Control RAS1 evader1 keeps
// braking band approach.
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
  static void CheckF(string name,object got,float want){
    bool ok = got!=null && Math.Abs(Convert.ToSingle(got)-want)<0.02f;
    Console.WriteLine((ok?"PASS ":"FAIL ")+name+" got="+(got??"null")+" want="+want);
    if(!ok) fails++;
  }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var ev=asm.GetType("GameMod.EvaderDriver");
    Check("IsContactCharge melee eligible",Call(ev,"IsContactCharge",3,true),true);
    Check("IsContactCharge melee ineligible",Call(ev,"IsContactCharge",3,false),false);
    Check("IsContactCharge meleehome",Call(ev,"IsContactCharge",6,false),true);
    Check("IsContactCharge getto",Call(ev,"IsContactCharge",9,false),true);
    Check("IsContactCharge evader control",Call(ev,"IsContactCharge",1,true),false);
    Check("IsContactCharge nest",Call(ev,"IsContactCharge",7,true),false);
    Check("IsContactCharge stinger far band",Call(ev,"IsContactCharge",10,true),false);
    // Tubbs charge: full combat speed at every gap
    CheckF("ChargeSpeed Tubbs gap7.3",Call(ev,"ChargeSpeed",3,true,18f,4f,7.3f),18f);
    CheckF("ChargeSpeed Tubbs gap2.3",Call(ev,"ChargeSpeed",3,true,18f,4f,2.3f),18f);
    CheckF("ChargeSpeed Tubbs gap0.1",Call(ev,"ChargeSpeed",3,true,18f,4f,0.1f),18f);
    CheckF("ChargeSpeed meleehome",Call(ev,"ChargeSpeed",6,false,10f,4f,1f),10f);
    CheckF("ChargeSpeed getto normal",Call(ev,"ChargeSpeed",9,false,8f,4f,1f),8f);
    // Old braking value, for the record / control kinds
    CheckF("BrakingSpeed Tubbs old cap",Call(ev,"BrakingSpeed",18f,4f,7.3f),8.14f);
    CheckF("ChargeSpeed evader control brakes",Call(ev,"ChargeSpeed",1,true,9.6f,16f,2f),8.5f);
    CheckF("ChargeSpeed melee ineligible brakes",Call(ev,"ChargeSpeed",3,false,18f,4f,7.3f),8.14f);
    // acc_scale = max(1, attack percent)
    CheckF("AccelScaleFor Tubbs 18/14.4",Call(ev,"AccelScaleFor",18f,14.4f),1.25f);
    CheckF("AccelScaleFor normal",Call(ev,"AccelScaleFor",9.6f,9.6f),1f);
    CheckF("AccelScaleFor flee<1 floor",Call(ev,"AccelScaleFor",5f,10f),1f);
    CheckF("AccelScaleFor zero guard",Call(ev,"AccelScaleFor",5f,0f),1f);
    // 1-D delivered sim: from rest 20m out, contact
    // 2.71m, dt 1/60, accel 4*1.25=5, goal ChargeSpeed.
    // D3 charge must arrive materially faster than the
    // old braking cap (accel 4, goal BrakingSpeed).
    double tNew=Sim(ev,true), tOld=Sim(ev,false);
    Console.WriteLine("sim charge t="+tNew.ToString("F2")+"s old-braking t="+tOld.ToString("F2")+"s");
    Check("sim charge faster than braking",tNew<tOld-0.5,true);
    Check("sim charge under 2.8s",tNew<2.8,true);
    Console.WriteLine("FAILS "+fails);
    Environment.Exit(fails==0?0:1);
  }
  static double Sim(Type ev,bool charge){
    double dist=20.0, vel=0.0, t=0.0, dt=1.0/60.0;
    while(dist>2.71 && t<30){
      float gap=(float)(dist-2.71);
      object g = charge
        ? Call(ev,"ChargeSpeed",3,true,18f,4f,gap)
        : Call(ev,"BrakingSpeed",18f,4f,gap);
      if(g==null) return 99;
      double goal=Convert.ToDouble(g);
      double acc = charge?5.0:4.0;
      double dv=goal-vel;
      if(dv>acc*dt) dv=acc*dt; if(dv<-acc*dt) dv=-acc*dt;
      vel+=dv; dist-=vel*dt; t+=dt;
    }
    return t;
  }
}
