// Dec30 L6 boss orient/gravity/pickup harness.
// Independent expectations, not fix-helper echoes:
// (1) Orientation: deployed sidecar boss pos/rotation +
//     boss-door pos. Placed forward must point at the
//     door (D3 intro keeps placed orient, AIGame
//     HM_INTRO_CUTSCENE sets no orient). Shipped
//     RotationFromMatrix quaternion forward dotted with
//     boss->door direction must be > +0.9. Bad control
//     live 39E4732F negated the forward row: dot < -0.9
//     (Jason flight: door opened on the boss's back).
// (2) Corpse gravity: death mode falls under shipped
//     GravityStep, lands at floor+rest, grounded stops,
//     living modes never fall, floorless cap exists.
//     Live has no death-fall decision at all.
// (3) Pickup: tug hover / Phoenix positions from the
//     flight log + sidecar; shipped attach drive dest
//     must be inside reach and reachable at rail speed
//     before the escape chain, re-drive bounded, rail
//     drive entry point + log strings present in DLL.
//     Live DriveActorTo did nothing for rail actors.
using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
class Harness {
 static int fails;
 static Assembly A;
 static void Check(string n,bool ok,object d){
  Console.WriteLine((ok?"PASS ":"FAIL ")+n+" "+d);
  if(!ok)fails++; }
 static object Call(Type ty,string m,params object[] args){
  if(ty==null)return null;
  MethodInfo mi=null;
  foreach(MethodInfo x in ty.GetMethods(
   BindingFlags.Public|BindingFlags.NonPublic|
   BindingFlags.Static))
   if(x.Name==m&&x.GetParameters().Length==args.Length)
    mi=x;
  if(mi==null){Console.WriteLine("NOMETHOD "+m);
   return null;}
  try{return mi.Invoke(null,args);}
  catch(Exception ex){Console.WriteLine("CALLFAIL "+
   m+" "+ex.InnerException);return null;} }
 static float F(object o,string f){
  return (float)o.GetType().GetField(f).GetValue(o); }
 static double[] Nums(string s){
  var ms=Regex.Matches(s,@"-?\d+\.?\d*(?:[eE]-?\d+)?");
  double[] r=new double[ms.Count];
  for(int i=0;i<ms.Count;i++)
   r[i]=double.Parse(ms[i].Value,
    System.Globalization.CultureInfo.InvariantCulture);
  return r; }
 static void Main(string[] args){
  string dir=Path.GetDirectoryName(
   Path.GetFullPath(args[0]));
  AppDomain.CurrentDomain.AssemblyResolve+=
   delegate(object s,ResolveEventArgs e){
    string p=Path.Combine(dir,
     new AssemblyName(e.Name).Name+".dll");
    return File.Exists(p)?Assembly.LoadFrom(p):null;};
  A=Assembly.LoadFrom(args[0]);
  Type reactors=A.GetType("GameMod.D3Reactors");
  Type script=A.GetType("GameMod.ScriptState");
  Check("types",reactors!=null&&script!=null,
   "D3Reactors/ScriptState present");

  // --- (1) orientation from deployed sidecar ---
  string side=File.ReadAllText(args[1]);
  Match bm=Regex.Match(side,
   "\"name\":\\s*\"Boss\"[^}]*?\"pos\":\\s*\\[([^\\]]+)\\][^}]*?\"rotation\":\\s*\\[([^\\]]+)\\]");
  Match dm=Regex.Match(side,
   "\"name\":\\s*\"BossDoor\"[^}]*?\"pos\":\\s*\\[([^\\]]+)\\]");
  Check("sidecar.boss",bm.Success&&dm.Success,
   "boss+door records found");
  double[] bp=Nums(bm.Groups[1].Value);
  double[] rot=Nums(bm.Groups[2].Value);
  double[] dp=Nums(dm.Groups[1].Value);
  double dx=dp[0]-bp[0],dz=dp[2]-bp[2];
  double dl=Math.Sqrt(dx*dx+dz*dz); dx/=dl; dz/=dl;
  // forward row as placed in sidecar (geometry truth)
  double fx=rot[6],fz=rot[8];
  double fl=Math.Sqrt(fx*fx+fz*fz); fx/=fl; fz/=fl;
  double placedDot=fx*dx+fz*dz;
  Check("sidecar.placedFacesDoor",placedDot>0.9,
   "placed fwd dot boss->door="+placedDot.ToString("F3"));
  // shipped forward-row extraction (pure; LookRotation
  // itself is a Unity ECall and cannot run headless)
  float[] rows=new float[9];
  for(int i=0;i<9;i++)rows[i]=(float)rot[i];
  object fwdO=Call(reactors,"ForwardFromMatrixRows",rows);
  Check("orient.forwardRow",fwdO!=null,"forward built");
  if(fwdO!=null){
   double vx=F(fwdO,"x"),vz=F(fwdO,"z");
   double vl=Math.Sqrt(vx*vx+vz*vz); vx/=vl; vz/=vl;
   double dot=vx*dx+vz*dz;
   Check("orient.facesDoor",dot>0.9,
    "shipped fwd dot boss->door="+dot.ToString("F3")+
    " (live negated row: ~-1, back to player)");
  }
  // IL proof on the shipped RotationFromMatrix itself:
  // live negated the forward row (neg opcodes in IL);
  // fixed code must contain no neg in that method.
  MethodInfo rm=null;
  foreach(MethodInfo x in reactors.GetMethods(
   BindingFlags.Public|BindingFlags.NonPublic|
   BindingFlags.Static))
   if(x.Name=="RotationFromMatrix")rm=x;
  int negs=-1;
  if(rm!=null&&rm.GetMethodBody()!=null){
   byte[] il=rm.GetMethodBody().GetILAsByteArray();
   negs=0; foreach(byte b in il)if(b==0x65)negs++;
  }
  Check("orient.noNegationIL",negs==0,
   "neg opcodes in RotationFromMatrix IL="+negs+
   " (live: 3, forward row negated)");

  // --- (2) corpse gravity ---
  object a1=Call(reactors,"BossDeathFallAllowed",4,2,false);
  object a2=Call(reactors,"BossDeathFallAllowed",2,0,false);
  object a3=Call(reactors,"BossDeathFallAllowed",4,2,true);
  object a4=Call(reactors,"BossDeathFallAllowed",1,0,false);
  Check("corpse.fallDecision",
   a1 is bool&&(bool)a1&&a2 is bool&&!(bool)a2&&
   a3 is bool&&!(bool)a3&&a4 is bool&&!(bool)a4,
   "death falls, combat/intro/grounded do not");
  object rest=Call(reactors,"BossRestOffsetY",5.6598f);
  Check("corpse.restOffset",
   rest is float&&Math.Abs((float)rest-1.41495f)<0.01f,
   "rest="+rest);
  object cap1=Call(reactors,"BossFallCapped",39f);
  object cap2=Call(reactors,"BossFallCapped",41f);
  Check("corpse.floorlessCap",
   cap1 is bool&&!(bool)cap1&&cap2 is bool&&(bool)cap2,
   "cap at 40m");
  // simulate fall: killed 12m above floor, 10Hz ticks,
  // shipped GravityStep; must land, not hover/fall thru
  float y=12f,vel=0f; int ticks=0; bool landed=false;
  float restY=rest is float?(float)rest:0f;
  while(ticks<200){
   object nv=Call(reactors,"GravityStep",vel,0.1f);
   if(!(nv is float))break;
   vel=(float)nv; y+=vel*0.1f; ticks++;
   if(y<=restY){y=restY;landed=true;break;}
  }
  Check("corpse.lands",landed&&ticks<40&&rest is float&&Math.Abs(y-restY)<0.01f,
   "landed y="+y.ToString("F2")+" ticks="+ticks+
   " (live: corpse lays in air, no fall)");
  string dll=Encoding.Unicode.GetString(
   File.ReadAllBytes(args[0]));
  Check("corpse.dllWiring",
   dll.Contains("death fall floor stop")&&
   dll.Contains("facingPlayerDot"),
   "death-fall + wake-facing log strings in DLL");

  // --- (3) pickup locomotion ---
  // flight log: tug hover (589.4,-97.1,626.6),
  // Phoenix (589.3,-110.7,626.5), reach 6, dist 13.61
  Assembly ue=Assembly.LoadFrom(Path.Combine(dir,
   "UnityEngine.CoreModule.dll"));
  Type v3=ue.GetType("UnityEngine.Vector3");
  object child=Activator.CreateInstance(v3,
   589.3487f,-110.7484f,626.461f);
  object dest=Call(script,"AttachDriveDest",child,6f,false);
  Check("pickup.driveDest",dest!=null,"dest built");
  if(dest!=null){
   double ddx=F(dest,"x")-589.3487,
          ddy=F(dest,"y")+110.7484,
          ddz=F(dest,"z")-626.461;
   double dd=Math.Sqrt(ddx*ddx+ddy*ddy+ddz*ddz);
   Check("pickup.destInReach",dd<=6.0&&ddy>0,
    "dest dist to child="+dd.ToString("F2")+
    " above="+ddy.ToString("F2"));
   // tug steps at rail speed 4 m/s, 10Hz, to dest:
   double px=589.434,py=-97.1342,pz=626.5529;
   double tx=F(dest,"x"),ty=F(dest,"y"),tz=F(dest,"z");
   int steps=0; double dist=99;
   while(steps<200){
    double ex=tx-px,ey=ty-py,ez=tz-pz;
    double ed=Math.Sqrt(ex*ex+ey*ey+ez*ez);
    if(ed<=0.4){px=tx;py=ty;pz=tz;}
    else{px+=ex/ed*0.4;py+=ey/ed*0.4;pz+=ez/ed*0.4;}
    steps++;
    double cx=px-589.3487,cy=py+110.7484,cz=pz-626.461;
    dist=Math.Sqrt(cx*cx+cy*cy+cz*cz);
    if(dist<=6.0)break;
   }
   Check("pickup.arrives",dist<=6.0&&steps<=50,
    "within reach dist="+dist.ToString("F2")+
    " after "+(steps*0.1).ToString("F1")+
    "s at 4m/s (live: never moved, dist stayed 13.61)");
  }
  object rd1=Call(script,"AttachRedriveAllowed",13.61f,6f);
  object rd2=Call(script,"AttachRedriveAllowed",80f,6f);
  object rd3=Call(script,"AttachRedriveAllowed",5f,6f);
  Check("pickup.redriveBounded",
   rd1 is bool&&(bool)rd1&&rd2 is bool&&!(bool)rd2&&
   rd3 is bool&&!(bool)rd3,
   "re-drive in area only");
  object sil=Call(reactors,"DriveCompletionSilent",-1000);
  object sil2=Call(reactors,"DriveCompletionSilent",5);
  Check("pickup.silentDrive",
   sil is bool&&(bool)sil&&sil2 is bool&&!(bool)sil2,
   "attach drive does not broadcast goal-complete");
  Check("pickup.dllWiring",
   dll.Contains("drive_to ")&&
   dll.Contains("re-drive to child"),
   "rail drive + re-drive log strings in DLL");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
