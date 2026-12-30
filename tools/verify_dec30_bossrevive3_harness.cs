// Dec30 L6 boss revive3 harness. Independent of the
// fix helper: drives the shipped ScriptStateCore
// ScheduleRoot/Tick/Apply with sidecar-shaped records
// (ScriptActionCtr + goal_uid guards, as deployed L6
// scripts 84/85/86/67) through the flight sequence
// gid0 -> gid5 -> gid3. Bad control = live 92E5225E:
// broadcast goal-complete dispatch scheduled every
// root at gid0 and ScheduleRoot incremented each
// root counter before guard evaluation, so ctr<1
// poisoned scripts 85/86 before their matching gid
// arrived (pickup/escape2 guard-skipped in flight;
// script67 fired only via the poisoned ctr085).
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
class Harness {
 static int fails;
 static Assembly A;
 static Type Core, StoreT, RecT, CondT;
 static void Check(string n,bool ok,object d){
  Console.WriteLine((ok?"PASS ":"FAIL ")+n+" "+d);
  if(!ok)fails++; }
 static object New(Type t){
  return Activator.CreateInstance(t,
   BindingFlags.Public|BindingFlags.NonPublic|
   BindingFlags.Instance,null,null,null); }
 static void Set(object o,string f,object v){
  o.GetType().GetField(f).SetValue(o,v); }
 static object Get(object o,string f){
  return o.GetType().GetField(f).GetValue(o); }
 static object CallC(string m,params object[] args){
  MethodInfo mi=null;
  foreach(MethodInfo x in Core.GetMethods(
   BindingFlags.Public|BindingFlags.NonPublic|
   BindingFlags.Static))
   if(x.Name==m&&x.GetParameters().Length==args.Length)
    mi=x;
  if(mi==null){Console.WriteLine("NOMETHOD "+m);
   return null;}
  try{return mi.Invoke(null,args);}
  catch(Exception ex){Console.WriteLine("CALLFAIL "+
   m+" "+ex.InnerException);return null;} }
 static object Cond(string kind,int idx,string op,
  float val){
  object c=New(CondT);
  Set(c,"Kind",kind); Set(c,"Index",idx);
  Set(c,"Op",op); Set(c,"Value",val);
  return c; }
 static object Rec(int script,string op,string fn,
  string target,string path,float atS,
  params object[] conds){
  object r=New(RecT);
  Set(r,"Op",op); Set(r,"Fn",fn);
  Set(r,"Script",script); Set(r,"RootScript",script);
  Set(r,"Route","goal_complete");
  Set(r,"GuardGroup",script+":0");
  Set(r,"ConsumerActive",true);
  Set(r,"GuardSupported",true);
  Set(r,"PhysicalActive",true);
  Set(r,"AtS",atS);
  Set(r,"TargetKind","object");
  Set(r,"TargetName",target);
  Set(r,"PathName",path);
  Set(r,"Index",-1); Set(r,"TimerId",-1);
  IList gc=(IList)Get(r,"GuardConditions");
  foreach(object c in conds)gc.Add(c);
  return r; }
 static object CtrGoal(int script,int gid){
  return null; }
 static List<object> Actions;
 static object ActionList(){
  Type lt=typeof(List<>).MakeGenericType(RecT);
  object l=Activator.CreateInstance(lt);
  MethodInfo add=lt.GetMethod("Add");
  foreach(object r in Actions)add.Invoke(l,
   new object[]{r});
  return l; }
 static int Fires(object store,int script){
  IDictionary d=(IDictionary)Get(store,"ScriptFires");
  return d.Contains(script)?(int)d[script]:0; }
 // Broadcast dispatch exactly as OnGoalCompleteExternal:
 // every goal_complete root scheduled, then ApplyDue.
 static List<string> FireGid(object store,int[] roots,
  int gid,float now){
  Set(store,"GoalUid",gid);
  object acts=ActionList();
  foreach(int root in roots)
   CallC("ScheduleRoot",store,acts,root,now,false,true);
  Set(store,"GoalUid",-1);
  return ApplyDue(store,now); }
 static List<string> ApplyDue(object store,float now){
  var fx=new List<string>();
  IEnumerable due=(IEnumerable)CallC("Tick",store,now);
  if(due==null)return fx;
  foreach(object p in due){
   object e=CallC("Apply",store,p,now);
   if(e!=null)fx.Add((string)e); }
  return fx; }
 static bool Has(List<string> fx,string sub){
  foreach(string s in fx)if(s.Contains(sub))return true;
  return false; }
 static object CallR(string m,params object[] args){
  Type ty=A.GetType("GameMod.D3Reactors");
  if(ty==null)return null;
  MethodInfo mi=ty.GetMethod(m,BindingFlags.Public|
   BindingFlags.NonPublic|BindingFlags.Static);
  if(mi==null)return null;
  try{return mi.Invoke(null,args);}
  catch(Exception ex){Console.WriteLine("CALLFAIL "+
   m+" "+ex.InnerException);return null;} }
 static void Main(string[] args){
  string dir=Path.GetDirectoryName(
   Path.GetFullPath(args[0]));
  AppDomain.CurrentDomain.AssemblyResolve+=
   delegate(object s,ResolveEventArgs e){
    string p=Path.Combine(dir,
     new AssemblyName(e.Name).Name+".dll");
    return File.Exists(p)?Assembly.LoadFrom(p):null;};
  A=Assembly.LoadFrom(args[0]);
  Core=A.GetType("GameMod.ScriptStateCore");
  StoreT=A.GetType("GameMod.ScriptStateCore+Store");
  RecT=A.GetType(
   "GameMod.D3Sidecar+ScriptStateActionRecord");
  CondT=A.GetType(
   "GameMod.D3Sidecar+GuardConditionRecord");
  Check("types",Core!=null&&StoreT!=null&&
   RecT!=null&&CondT!=null,"core/record types present");
  if(Core==null){Console.WriteLine("FAILS "+fails);
   Environment.Exit(1);}
  Actions=new List<object>{
   // 84 TugPicksUpShip1: ctr<1 && goal_uid==0
   Rec(84,"ai_follow_path_simple",
    "aAIGoalFollowPathSimple","TugShip","TugPathIn2",0f,
    Cond("script_counter",84,"<",1f),
    Cond("goal_uid",0,"==",0f)),
   // 85 TugPicksUpShip2: ctr<1 && goal_uid==5
   Rec(85,"ai_pick_up_object","aAIGoalPickUpObject",
    "CrashedShip",null,0f,
    Cond("script_counter",85,"<",1f),
    Cond("goal_uid",0,"==",5f)),
   Rec(85,"play_streaming_sound","aSoundPlaySteaming",
    null,null,0f,
    Cond("script_counter",85,"<",1f),
    Cond("goal_uid",0,"==",5f)),
   // 86 TugEscapeCamera2: ctr<1 && goal_uid==3
   Rec(86,"ai_follow_path_simple",
    "aAIGoalFollowPathSimple","TugShip",
    "TugShipEscape2",0f,
    Cond("script_counter",86,"<",1f),
    Cond("goal_uid",0,"==",3f)),
   // 82 delete control: goal_uid only, no ctr guard
   Rec(82,"delete","aObjDelete","OldShip",null,0f,
    Cond("goal_uid",0,"==",2f)),
   // 67-style: ctr085>0 gate on escape
   Rec(67,"ai_follow_path_simple",
    "aAIGoalFollowPathSimple","TugShip",
    "TugEscapePath",0f,
    Cond("script_counter",67,"<",1f),
    Cond("script_counter",85,">",0f)),
   // interval one-shot control: ctr<1 && var1==1
   Rec(900,"var_set","aUserVarSet",null,null,0f,
    Cond("script_counter",900,"<",1f),
    Cond("var",1,"==",1f)),
   // delayed-group control: at_s stage, ctr<1
   Rec(901,"var_set","aUserVarSet",null,null,5f,
    Cond("script_counter",901,"<",1f)),
  };
  // var_set index/value for 900/901
  Set(Actions[6],"Index",2); Set(Actions[6],"Value",7f);
  Set(Actions[7],"Index",3); Set(Actions[7],"Value",9f);
  object store=New(StoreT);
  int[] roots=new int[]{84,85,86,82};
  // gid0: only 84 executes; 85/86 counters untouched
  List<string> fx=FireGid(store,roots,0,10f);
  Check("gid0.pathin2",Has(fx,"TugPathIn2"),
   "script84 follow TugPathIn2 applied: "+
   string.Join(";",fx.ToArray()));
  Check("gid0.noPickup",!Has(fx,"ai_pick_up_object"),
   "pickup not yet (gid0)");
  Check("gid0.ctr85clean",Fires(store,85)==0,
   "ctr85="+Fires(store,85)+" guard-skip must not count");
  Check("gid0.ctr86clean",Fires(store,86)==0,
   "ctr86="+Fires(store,86)+" guard-skip must not count");
  Check("gid0.ctr84one",Fires(store,84)==1,
   "ctr84="+Fires(store,84)+" executed once");
  // script67 before pickup must stay shut, uncounted
  fx=FireGid(store,new int[]{67},-1,11f);
  Check("s67.beforePickupShut",fx.Count==0,
   "ctr085=0: escape gate shut");
  Check("s67.skipUncounted",Fires(store,67)==0,
   "ctr67="+Fires(store,67));
  // gid5: pickup executes (the flight failure)
  fx=FireGid(store,roots,5,20f);
  Check("gid5.pickup",Has(fx,"ai_pick_up_object"),
   "script85 pickup applied: "+
   string.Join(";",fx.ToArray()));
  Check("gid5.ctr85one",Fires(store,85)==1,
   "ctr85="+Fires(store,85));
  Check("gid5.noEscape2",!Has(fx,"TugShipEscape2"),
   "escape2 waits for gid3");
  // script67 after pickup opens legitimately
  fx=FireGid(store,new int[]{67},-1,21f);
  Check("s67.afterPickupOpen",Has(fx,"TugEscapePath"),
   "ctr085>0 after real pickup: escape applied");
  // gid3: escape2 executes
  fx=FireGid(store,roots,3,30f);
  Check("gid3.escape2",Has(fx,"TugShipEscape2"),
   "script86 follow TugShipEscape2 applied");
  Check("gid3.ctr86one",Fires(store,86)==1,
   "ctr86="+Fires(store,86));
  // one-shot preserved: gid5 again does not re-pickup
  fx=FireGid(store,roots,5,40f);
  Check("gid5.againNoPickup",!Has(fx,"ai_pick_up_object"),
   "one-shot ctr guard still holds");
  Check("gid5.againCtr85",Fires(store,85)==1,
   "ctr85 stays 1, got "+Fires(store,85));
  // delete control (no ctr): gid2 still fires after
  // earlier broadcasts
  fx=FireGid(store,roots,2,50f);
  Check("gid2.deleteControl",fx.Count>0,
   "no-ctr delete root applied: "+
   string.Join(";",fx.ToArray()));
  // interval one-shot: polls before condition true
  // must not poison
  object store2=New(StoreT);
  fx=FireGid(store2,new int[]{900},-1,0f);
  fx=FireGid(store2,new int[]{900},-1,1f);
  Check("interval.pollsUncounted",
   Fires(store2,900)==0,
   "ctr900="+Fires(store2,900)+" after 2 shut polls");
  IDictionary vars=(IDictionary)Get(store2,"Vars");
  vars[1]=1f;
  fx=FireGid(store2,new int[]{900},-1,2f);
  Check("interval.firesWhenTrue",fx.Count>0,
   "var_set applied once condition true");
  fx=FireGid(store2,new int[]{900},-1,3f);
  Check("interval.oneShot",fx.Count==0&&
   Fires(store2,900)==1,
   "ctr900="+Fires(store2,900));
  // delayed group: counts at schedule (unevaluated),
  // applies at due, one-shot after
  object store3=New(StoreT);
  Set(store3,"GoalUid",-1);
  CallC("ScheduleRoot",store3,ActionList(),901,0f,
   false,true);
  fx=ApplyDue(store3,0f);
  Check("delayed.notDue",fx.Count==0,"at_s=5 not due");
  fx=ApplyDue(store3,5f);
  Check("delayed.applies",fx.Count>0,
   "delayed var_set applied at due");
  CallC("ScheduleRoot",store3,ActionList(),901,10f,
   false,true);
  fx=ApplyDue(store3,15f);
  Check("delayed.oneShot",fx.Count==0,
   "second delayed firing guard-skipped");
  // boss revive pool / second kill (D3 AIGame
  // HM_DEATH_CHARGE shields=20; delivered damage)
  object rs=CallR("BossReviveShields",6000f);
  Check("boss.revive20",rs is float&&(float)rs==20f,
   "revive shields="+rs+" (D3 truth 20)");
  object mode=CallR("BossDamageModeScaled",
   20f,17f,20f,1.2f);
  Check("boss.secondKill",mode is int&&(int)mode==1,
   "delivered 20.4 vs pool20 = lethal clamp mode="+
   mode);
  object skip=CallR("BossCorpseHitSkip",0f,10f);
  Check("boss.corpseSkip",skip is bool&&(bool)skip,
   "corpse hits skip stock message");
  object skip2=CallR("BossCorpseHitSkip",20f,10f);
  Check("boss.revivedHittable",
   skip2 is bool&&!(bool)skip2,
   "revived boss hits are NOT corpse-skipped");
  Console.WriteLine("FAILS "+fails);
  Environment.Exit(fails==0?0:1);
 }
}
