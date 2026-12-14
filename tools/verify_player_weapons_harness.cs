using System;
using System.Reflection;
class H {
  static int pass=0, fail=0;
  static void Check(string n, bool c){ if(c){pass++;Console.WriteLine("PASS "+n);} else {fail++;Console.WriteLine("FAIL "+n);} }
  static object Call(Type t,string m,params object[] a){
    var mi=t.GetMethod(m,BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public);
    return mi.Invoke(null,a);
  }
  static void Main(string[] args){
    var asm=Assembly.LoadFrom(args[0]);
    var t=asm.GetType("GameMod.PlayerWeapons");
    Check("type exists", t!=null);
    // GrantDecision(owned,pool,max,count,out accepted,out energy)
    object[] a={false,0,10000,5000,false,0f};
    int pool=(int)Call(t,"GrantDecision",a);
    Check("vauss new grant 5000 accepted", pool==5000 && (bool)a[4]);
    a=new object[]{true,9000,10000,5000,false,0f};
    pool=(int)Call(t,"GrantDecision",a);
    Check("vauss owned cap 10000", pool==10000 && (bool)a[4]);
    a=new object[]{true,10000,10000,5000,false,0f};
    pool=(int)Call(t,"GrantDecision",a);
    Check("vauss full refused", pool==10000 && !(bool)a[4]);
    a=new object[]{true,0,0,0,false,0f};
    pool=(int)Call(t,"GrantDecision",a);
    Check("owned energy gun +20", (float)a[5]==20f && (bool)a[4]);
    a=new object[]{500,1000,100,false};
    pool=(int)Call(t,"AmmoDecision",a);
    Check("napalm tank +100", pool==600 && (bool)a[3]);
    bool[] owned=new bool[10]; bool[] can=new bool[10];
    owned[0]=owned[8]=owned[9]=true; can[0]=can[8]=can[9]=true;
    Check("cycle EMD->Omega shared toggle", (int)Call(t,"CycleNext",owned,can,8,false)==9);
    Check("cycle Omega->Laser wrap", (int)Call(t,"CycleNext",owned,can,9,false)==0);
    Check("cycle prev Laser->Omega", (int)Call(t,"CycleNext",owned,can,0,true)==9);
    can[9]=false;
    Check("cycle skips cannot-fire", (int)Call(t,"CycleNext",owned,can,8,false)==0);
    Check("autoselect outrank+dry", (bool)Call(t,"AutoSelect",1,0,false));
    Check("autoselect no steal when current fires", !(bool)Call(t,"AutoSelect",1,0,true));
    Check("hud napalm tenths", (string)Call(t,"HudAmmoText",500,8,7f)=="50.0");
    Check("hud vauss rounds", (string)Call(t,"HudAmmoText",4983,0,17f)=="4983");
    Check("hud energy null", Call(t,"HudAmmoText",0,0,0f)==null);
    Check("derive collected", (bool)Call(t,"DeriveOwned",2,1,false));
    Check("derive uncollected", !(bool)Call(t,"DeriveOwned",2,2,true));
    Check("derive no-placement save unlock", (bool)Call(t,"DeriveOwned",0,0,true));
    // Napalm burn decisions (damage.cpp: +2s/hit, cap 10)
    Check("burn add 0+2", (float)Call(t,"BurnAdd",0f,2f,10f)==2f);
    Check("burn add stacks", (float)Call(t,"BurnAdd",6f,2f,10f)==8f);
    Check("burn add caps 10", (float)Call(t,"BurnAdd",9f,2f,10f)==10f);
    Check("burn tick dps 4x1x1", (float)Call(t,"BurnTickDamage",4f,1f,1f)==4f);
    Check("burn tick factor", (float)Call(t,"BurnTickDamage",4f,1f,0.5f)==2f);
    // Plasma energy gate (0.1/volley)
    Check("plasma energy enough", (bool)Call(t,"EnergyDecision",0.1f,0.1f));
    Check("plasma energy dry", !(bool)Call(t,"EnergyDecision",0.05f,0.1f));
    Check("hud napalm after volley 49.3", (string)Call(t,"HudAmmoText",493,8,7f)=="49.3");
    // Rest guns (Dec 14): Fusion charge scalar
    Check("fusion tap x1", (float)Call(t,"FusionScalar",0f,3f,3f,-1f)==1f);
    Check("fusion 3s hold x4", (float)Call(t,"FusionScalar",3f,3f,3f,-1f)==4f);
    Check("fusion 6s uncapped x7", (float)Call(t,"FusionScalar",6f,3f,3f,-1f)==7f);
    Check("fusion cap honoured", (float)Call(t,"FusionScalar",6f,3f,3f,4f)==4f);
    // MassDriver zoom FOV (delay .5 full 1.0 target 18)
    Check("zoom pre-delay base", (float)Call(t,"ZoomFov",0.4f,0.5f,1f,18f,90f)==90f);
    Check("zoom mid 54", (float)Call(t,"ZoomFov",0.75f,0.5f,1f,18f,90f)==54f);
    Check("zoom full 18", (float)Call(t,"ZoomFov",1.5f,0.5f,1f,18f,90f)==18f);
    // Quad scalars
    Check("quad energy x2", (float)Call(t,"QuadCost",0.15f,true,2f)==0.3f);
    Check("quad wait +25pct", Math.Abs((float)Call(t,"QuadCost",0.25f,true,1.25f)-0.3125f)<0.0001f);
    Check("nonquad cost plain", (float)Call(t,"QuadCost",0.15f,false,2f)==0.15f);
    Check("quad mask 30 = 4 bolts", (int)Call(t,"MaskBolts",30)==4);
    Check("mask 6 = 2 bolts", (int)Call(t,"MaskBolts",6)==2);
    Check("mask 8 = 1 bolt", (int)Call(t,"MaskBolts",8)==1);
    // Omega dps/leech/cone
    Check("omega dps tick", Math.Abs((float)Call(t,"OmegaDamage",30f,0.1f,1f)-3f)<0.0001f);
    Check("omega leech 10pct", Math.Abs((float)Call(t,"OmegaLeech",3f,0.1f)-0.3f)<0.0001f);
    Check("omega in cone+range", (bool)Call(t,"OmegaInCone",0.9f,0.8f,9f,10f));
    Check("omega out of cone", !(bool)Call(t,"OmegaInCone",0.5f,0.8f,5f,10f));
    Check("omega out of range", !(bool)Call(t,"OmegaInCone",1f,0.8f,11f,10f));
    // Gunboy grant cap 4
    object[] g={0,4,1,false};
    Check("gunboy grant 0->1", (int)Call(t,"GunboyGrant",g)==1 && (bool)g[3]);
    g=new object[]{4,4,1,false};
    Check("gunboy full refused", (int)Call(t,"GunboyGrant",g)==4 && !(bool)g[3]);
    Console.WriteLine("RESULT PASS="+pass+" FAIL="+fail);
    Environment.Exit(fail==0?0:1);
  }
}
