using System;
using System.Linq;
using NinjaTrader.NinjaScript.AddOns.Kinfx;
class RiskTests {
 static int Main(string[] args) {
  var cases=typeof(RiskTests).GetMethods(System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Static)
    .Where(m=>m.ReturnType==typeof(void)&&m.GetParameters().Length==0&&!m.Name.StartsWith("<")).ToArray();
  if(cases.Length==0)return 3;
  foreach(var test in cases)try{test.Invoke(null,null);}catch(Exception ex){Console.WriteLine("FAIL "+test.Name+" "+ex.InnerException);return 1;}
  return 0;
 }
 static void Eq(object want,object got) { if(want==null||got==null){ if(want!=got) throw new Exception("expected "+(want??"<null>")+" got "+(got??"<null>")); return; } if(!want.Equals(got)) throw new Exception("expected "+want+" got "+got); }
 // Issue #5: exercise the actual persistence methods, not a second serializer.
 static void XmlDoubleRoundtripIsExact() {
  foreach(var field in typeof(RiskSettings).GetFields()) {
   if(field.FieldType!=typeof(double))continue;
   foreach(double value in new[]{0.12345678901234566,1.2345678901234567,12.345678901234567}) {
    var row=new SavedAccount{Name="Synthetic precision"};field.SetValue(row.Settings,value);
    var xml=SettingsStore.ToXml(new[]{row},"MES 12-26","UTC",0);
    var back=SettingsStore.FromXml(System.Xml.Linq.XElement.Parse(xml.ToString()))[0];
    Eq(BitConverter.DoubleToInt64Bits(value),BitConverter.DoubleToInt64Bits((double)field.GetValue(back.Settings)));
   }
  }
 }
 static void XmlDoubleRejectsGroupingCommas() {
  foreach(var field in typeof(RiskSettings).GetFields()) {
   if(field.FieldType!=typeof(double))continue;
   foreach(string value in new[]{"0,125","1,000","1,2,3"}) {
    var xml=SettingsStore.ToXml(new[]{new SavedAccount{Name="Synthetic grammar"}},"MES 12-26","UTC",0);
    xml.Element("Account").Elements().Single(e=>e.Attribute(field.Name)!=null).SetAttributeValue(field.Name,value);
    bool refused=false;try{SettingsStore.FromXml(xml);}catch(FormatException){refused=true;}
    Eq(true,refused);
   }
  }
 }
 static void XmlBaselinePreservesSignedZeroAndIntent() {
  foreach(bool baselineSet in new[]{false,true}) {
   var row=new SavedAccount{Name="Synthetic baseline"};
   row.Settings.Baseline=BitConverter.Int64BitsToDouble(long.MinValue);row.Settings.BaselineSet=baselineSet;
   var xml=SettingsStore.ToXml(new[]{row},"MES 12-26","UTC",0);
   var back=SettingsStore.FromXml(System.Xml.Linq.XElement.Parse(xml.ToString()))[0];
   Eq(long.MinValue,BitConverter.DoubleToInt64Bits(back.Settings.Baseline));Eq(baselineSet,back.Settings.BaselineSet);
  }
 }
 static void DialogDraftPreservesInvalidFieldsAcrossLoad() {
  var initial=new RiskSettings{Floor=100,Baseline=-10,TrailDistance=20,HighWater=200,BestDay=30,TotalProfit=300,Consistency=50};
  foreach(string name in new[]{"Ratio","Target","Loss","MaxContracts","Floor","Baseline","TrailDistance","HighWater","BestDay","TotalProfit","Consistency"}) {
   var draft=new RiskSettingsDraft(initial);var field=typeof(RiskSettings).GetField(name);object before=field.GetValue(initial);
   foreach(string bad in new[]{"","wrong","1,000","NaN","1e400"}) {
    Eq(false,draft.Set(name,bad));Eq(true,draft.HasErrors);Eq(bad,draft.Text(name));Eq(before,field.GetValue(draft.Settings));
    var preset=initial.Clone();preset.Target=900;draft.Load(preset);Eq(bad,draft.Text(name));
    bool refused=false;try{draft.Build(false);}catch(ArgumentException){refused=true;}Eq(true,refused);
    Eq(true,draft.Set(name,SettingsStore.FieldText(before)));Eq(false,draft.HasErrors);
   }
   Eq(before,field.GetValue(initial)); // caller's settings never mutated
  }
 }
 static void DialogDraftBuildIsAtomicAndBitExact() {
  var initial=new RiskSettings{Baseline=BitConverter.Int64BitsToDouble(long.MinValue)};var draft=new RiskSettingsDraft(initial);
  Eq(true,draft.Set("Target","0.12345678901234566"));Eq(false,draft.Set("Floor","-1"));Eq(false,draft.Set("Consistency","101"));
  Eq(0.0,initial.Target);Eq(true,draft.HasErrors);Eq(true,draft.Set("Floor","0"));Eq(true,draft.Set("Consistency","100"));
  var result=draft.Build(false);Eq(BitConverter.DoubleToInt64Bits(0.12345678901234566),BitConverter.DoubleToInt64Bits(result.Target));Eq(long.MinValue,BitConverter.DoubleToInt64Bits(result.Baseline));Eq(false,result.BaselineSet);
  result.Target=99;Eq(0.12345678901234566,draft.Settings.Target);
  bool refused=false;try{draft.Build(true);}catch(ArgumentException){refused=true;}Eq(true,refused);
  Eq(true,draft.Set("HighWater","100"));Eq(true,draft.Set("TrailDistance","10"));Eq(true,draft.Build(true).LocalTrail);
 }
 static void DialogDraftCanRepairMultipleInvalidPresetFields() {
  var draft=new RiskSettingsDraft(new RiskSettings{Ratio=0,MaxContracts=0});
  Eq(true,draft.Set("Ratio","1"));Eq(true,draft.Set("MaxContracts","2"));Eq(true,draft.Build(false).Valid());
 }
 static void BulkAmount() {
  double v;
  Eq(true,BulkEdit.TryParseAmount("1000",out v)); Eq(1000.0,v);
  Eq(true,BulkEdit.TryParseAmount(" 250.5 ",out v)); Eq(250.5,v);
  Eq(true,BulkEdit.TryParseAmount("0",out v)); Eq(0.0,v);
  Eq(true,BulkEdit.TryParseAmount("-0",out v)); Eq(true,double.IsPositiveInfinity(1.0/v));
  foreach(string bad in new[]{"","  ","abc","-1","NaN","Infinity","1e400","1,000","0,125","1 000","12abc","--5"}) Eq(false,BulkEdit.TryParseAmount(bad,out v));
  Eq(false,BulkEdit.TryParseAmount(null,out v));
 }
 static void SettingsWarnings() {
  var ok=new RiskSettings{Ratio=1,Target=1000,Loss=500,MaxContracts=4};
  Eq("",SettingsAdvice.For(ok,"Follower",2));
  Eq("",SettingsAdvice.For(ok,"Leader",2));
  var noLimits=new RiskSettings{Ratio=1,Target=0,Loss=0,MaxContracts=4};
  Eq(true,SettingsAdvice.For(noLimits,"Follower",2).Contains("no daily"));
  var noLoss=new RiskSettings{Ratio=1,Target=1000,Loss=0,MaxContracts=4};
  Eq(true,SettingsAdvice.For(noLoss,"Follower",2).Contains("no daily loss"));
  var noTgt=new RiskSettings{Ratio=1,Target=0,Loss=500,MaxContracts=4};
  Eq(true,SettingsAdvice.For(noTgt,"Follower",2).Contains("no daily target"));
  var tiny=new RiskSettings{Ratio=0.2,Target=1000,Loss=500,MaxContracts=4};
  Eq(true,SettingsAdvice.For(tiny,"Follower",2).Contains("0 lots"));
  Eq(true,SettingsAdvice.For(tiny,"Follower",5).Equals(""));
  var cap=new RiskSettings{Ratio=3,Target=1000,Loss=500,MaxContracts=4};
  Eq(true,SettingsAdvice.For(cap,"Follower",2).Contains("Clamped"));
  cap.CapBehavior="Skip";Eq(true,SettingsAdvice.For(cap,"Follower",2).Contains("skipped"));
  Eq(true,SettingsAdvice.For(new RiskSettings{Ratio=double.NaN,Target=1,Loss=1,MaxContracts=4},"Follower",2).Contains("Ratio"));
  Eq("",SettingsAdvice.For(null,"Follower",2));
  // leader rows never get follower advice
  Eq("",SettingsAdvice.For(noLimits,"Leader",2));
  // reference lot size must be positive: unknown reference gives no lot warning
  Eq("",SettingsAdvice.For(tiny,"Follower",0));
 }
 // Mailbox contract: every task accepted by Post must run before Dispose returns, and a task refused after
 // Dispose must be visible to the caller (never a silent drop).
 static void WorkerRetention() {
  // 1) Accepted work queued behind a slow task still runs when Dispose is called.
  var ran=new System.Collections.Generic.List<int>();var started=new System.Threading.ManualResetEvent(false);var release=new System.Threading.ManualResetEvent(false);
  var w=new SerialWorker(ex=>{});
  Eq(true,w.Post(()=>{started.Set();release.WaitOne(5000);}));
  Eq(true,started.WaitOne(3000));
  for(int i=1;i<=5;i++){int n=i;Eq(true,w.Post(()=>{lock(ran)ran.Add(n);}));}
  var disposer=new System.Threading.Thread(()=>w.Dispose());disposer.Start();
  System.Threading.Thread.Sleep(100);release.Set();disposer.Join(6000);
  lock(ran)Eq("1,2,3,4,5",string.Join(",",ran));
  // 2) After Dispose a Post is refused AND reports it.
  Eq(false,w.Post(()=>{lock(ran)ran.Add(99);}));
  System.Threading.Thread.Sleep(100);lock(ran)Eq(false,ran.Contains(99));
  // 3) Accepted work posted from inside a running task during Dispose is still run (reentrant chain).
  var chain=new System.Collections.Generic.List<int>();var go=new System.Threading.ManualResetEvent(false);var w2=new SerialWorker(ex=>{});
  w2.Post(()=>{go.WaitOne(5000);bool ok=w2.Post(()=>{lock(chain)chain.Add(2);});lock(chain)chain.Add(ok?1:-1);});
  var d2=new System.Threading.Thread(()=>w2.Dispose());d2.Start();System.Threading.Thread.Sleep(100);go.Set();d2.Join(6000);
  // Post from inside a running task after Dispose began is REFUSED (-1), not retained: only work accepted BEFORE Dispose is guaranteed.
  lock(chain)Eq("-1",string.Join(",",chain));
  // 4) An exception in one task is reported and does not drop later accepted tasks.
  int errors=0;var later=new System.Collections.Generic.List<int>();var w3=new SerialWorker(ex=>System.Threading.Interlocked.Increment(ref errors));
  w3.Post(()=>{throw new InvalidOperationException("boom");});w3.Post(()=>{lock(later)later.Add(1);});w3.Dispose();
  Eq(1,errors);lock(later)Eq("1",string.Join(",",later));
 }
 // Issue #12: per-account reaction when a follower diverges. The DEFAULT is notify-only; flatten is an explicit opt-in.
 // This is a setting only: the engine has no automatic flatten, and Flatten stays disabled in this alpha.
 static void DivergencePolicy() {
  var s=new RiskSettings();
  Eq("LockNotify",s.OnDivergence);Eq(true,s.Valid());
  foreach(string bad in new[]{"","Notify","FlattenOnce","Retry",null}) {s.OnDivergence=bad;Eq(false,s.Valid());}
  var bad2=SettingsStore.ToXml(new[]{new SavedAccount{Name="A"}},"MES 12-26","UTC",0);
  bad2.Element("Account").Element("Copy").SetAttributeValue("OnDivergence","Retry");
  bool refused=false; try{ SettingsStore.FromXml(bad2); }catch(Exception){ refused=true; }
  Eq(true,refused);
 }
 static void Risk() {
  var s = new RiskSettings { Target=100, Loss=50, MaxContracts=4 };
  var l = new RiskLatch();
  Eq("",RiskPolicy.Evaluate(s,l,99,50000,true));
  Eq("Target hit",RiskPolicy.Evaluate(s,l,100,50000,true));
  Eq("Target hit",RiskPolicy.Evaluate(s,l,0,50000,true));
  Eq(false,RiskPolicy.CanEnter(s,l,0,0,1));
  Eq(2,RiskPolicy.ExitRemaining(3,1,5)); Eq(0,RiskPolicy.ExitRemaining(3,0,-2));
  var bad = new RiskSettings { Ratio=double.NaN }; Eq(false,bad.Valid());
  Eq("Telemetry invalid",RiskPolicy.Evaluate(s,new RiskLatch(),double.NaN,50000,true));
  Eq("Daily loss",RiskPolicy.Evaluate(s,new RiskLatch(),-50,50000,true));
  s.Floor=49000; Eq("Drawdown floor",RiskPolicy.Evaluate(s,new RiskLatch(),0,48999,true));
  Eq(false,RiskPolicy.CanEnter(s,new RiskLatch(),3,1,1));
  Eq("2026-07-01",RiskPolicy.TradingDay(new DateTime(2026,7,1,22,0,0,DateTimeKind.Utc),"Central Standard Time",17));
  Eq("2026-06-30",RiskPolicy.TradingDay(new DateTime(2026,7,1,21,59,0,DateTimeKind.Utc),"Central Standard Time",17));
 }
 static void Persistence() {
  var record = new SavedAccount { Name="Sim<&>", Settings=new RiskSettings {Target=100,Loss=75,CopyAtm=false, Baseline=7, BaselineSet=true}, Latch=new RiskLatch {Locked=true,Reason="Target hit"} };
  var x=SettingsStore.ToXml(new[]{record},"MES 12-26","Central Standard Time",17);
  var back=SettingsStore.FromXml(x)[0]; Eq(record.Name,back.Name); Eq(true,back.Latch.Locked); Eq(100.0,back.Settings.Target); Eq(7.0,back.Settings.Baseline);Eq(75.0,back.Settings.Loss);Eq(false,back.Settings.CopyAtm);
  Eq(false,SettingsStore.FromXml(x)[0].Settings.CopyAtm);
  string p=System.IO.Path.Combine(Environment.GetEnvironmentVariable("TMPDIR"),"kinfx-settings-test.xml");
  SettingsStore.AtomicSave(p,x); SettingsStore.AtomicSave(p,x); Eq(1,SettingsStore.FromXml(System.Xml.Linq.XElement.Load(p)).Count); System.IO.File.Delete(p);
  var map=new OcoMap(); Eq(map.Get("a","bracket"),map.Get("a","bracket")); Eq(false,map.Get("a","bracket").Equals(map.Get("b","bracket")));
 }
 static void Worker() {
  var done=new System.Threading.ManualResetEvent(false); var events=new System.Collections.Generic.List<int>();
  using(var w=new SerialWorker(ex=> { throw ex; })) {
   w.Post(()=>{events.Add(1); w.Post(()=>{events.Add(3);done.Set();}); events.Add(2);});
   Eq(true,done.WaitOne(3000)); Eq("1,2,3",string.Join(",",events));
  }
  var owner=new object(); Eq(true,SessionOwnership.Acquire(new[]{"A","B"},owner)); Eq(false,SessionOwnership.Acquire(new[]{"B"},new object())); SessionOwnership.Release(owner);
 }
 static void Ledger() {
  var l=new CopyLedger(); Eq(true,l.First("o")); Eq(false,l.First("o"));
  Eq(0,CopyLedger.ExitBudget(3,0,2)); Eq(1,CopyLedger.ExitBudget(3,2,1));
  Eq(false,CopyLedger.AllowNew(false,false)); Eq(true,CopyLedger.AllowNew(false,true));
 }
 static void Presets() {
  var p=PresetCatalog.All.Find(x=>x.Firm=="Lucid" && x.Plan=="Pro" && x.Size=="50K");
  var s=p.Apply(new RiskSettings(),"MES",false); Eq(0.0,s.Loss); Eq(40,s.MaxContracts); Eq(0.0,s.Floor);
  Eq(1200.0,p.Apply(new RiskSettings(),"ES",true).Loss);
  Eq(10,p.Apply(new RiskSettings(),"CL",false).MaxContracts);
  Eq(0.0,PresetCatalog.All.Find(x=>x.Firm=="Tradeify"&&x.Plan=="→ Select Daily"&&x.Size=="50K").Apply(new RiskSettings(),"ES",false).Loss);
  Eq(false,PresetCatalog.All.Exists(x=>x.Plan.Contains("停售")));
  Eq(250.0,PresetCatalog.All.Find(x=>x.Firm=="Tradeify"&&x.Plan=="Growth"&&x.Size=="50K").Apply(new RiskSettings {Target=250},"MES",false).Target);
 }
 static void ChangePolicy() {
  Eq(2,RiskPolicy.ChangeTotal(4,0,2,false,1,0,5,true));
  Eq(4,RiskPolicy.ChangeTotal(4,0,6,false,1,0,5,false));
  Eq(3,RiskPolicy.ChangeTotal(4,1,5,true,2,0,5,false));
  Eq(0,RiskPolicy.ChangeTotal(3,0,3,true,0,0,5,false));
  Eq(3,RiskPolicy.ChangeTotal(4,0,3,false,1,0,5,false));
 }
 // Unlock all (user request 2026-10-15): one decision per locked follower. "" = may be unlocked; otherwise the reason it stays locked.
 // Same conditions as the single-account unlock: connected, the instrument flat with no working orders, and risk no longer reached.
 static void UnlockAllDecidesPerAccount() {
  var s=new RiskSettings{Target=1000,Loss=500,MaxContracts=1};
  Eq("",RiskPolicy.UnlockBlock(s,true,true,-120,50000));
  Eq("Disconnected",RiskPolicy.UnlockBlock(s,false,true,0,50000));
  Eq("Position or working order on the instrument",RiskPolicy.UnlockBlock(s,true,false,0,50000));
  Eq("Daily loss still reached",RiskPolicy.UnlockBlock(s,true,true,-500,50000));
  Eq("Daily target still reached",RiskPolicy.UnlockBlock(s,true,true,1000,50000));
  Eq("Telemetry invalid",RiskPolicy.UnlockBlock(s,true,true,double.NaN,50000));
  var trail=new RiskSettings{LocalTrail=true,HighWater=50000,TrailDistance=2000,MaxContracts=1};
  Eq("Drawdown floor still reached",RiskPolicy.UnlockBlock(trail,true,true,0,47000));
  Eq("Settings invalid",RiskPolicy.UnlockBlock(new RiskSettings{Ratio=0},true,true,0,50000));
  // Order: a disconnected account is reported as disconnected even when it also is not flat.
  Eq("Disconnected",RiskPolicy.UnlockBlock(s,false,false,-900,50000));
  // CanUnlock (single-account path) agrees with the bulk decision on the risk part.
  Eq(true,RiskPolicy.CanUnlock(s,-120,50000,true));Eq(false,RiskPolicy.CanUnlock(s,-500,50000,true));
  foreach(var why in new[]{"Disconnected","Position or working order on the instrument","Daily loss still reached","Daily target still reached","Drawdown floor still reached","Telemetry invalid","Settings invalid"})
   Eq(false,Lang.T(why,"zh")==why);
 }
 static void DurableLock() {
  string p=System.IO.Path.Combine(Environment.GetEnvironmentVariable("TMPDIR"),"kinfx-latch-test.xml");
  SettingsStore.SaveLatch(p,"A","Daily loss"); Eq("Daily loss",SettingsStore.ReadLatches(p)["A"]);
  SettingsStore.SaveLatch(p,"B","Disconnected");Eq(2,SettingsStore.ReadLatches(p).Count);SettingsStore.RemoveLatch(p,"A");Eq(false,SettingsStore.ReadLatches(p).ContainsKey("A"));System.IO.File.Delete(p);
  var s=new RiskSettings {LocalTrail=true,HighWater=50000,TrailDistance=2000};Eq(false,RiskPolicy.CanUnlock(s,100,47000,true));
  Eq("History required",RiskPolicy.ConsistencyAdvice(new RiskSettings {Consistency=40}));
  Eq("Over advisory limit: 50.00%",RiskPolicy.ConsistencyAdvice(new RiskSettings {Consistency=40,BestDay=500,TotalProfit=1000}));
 }
 static void UnreadableLatchJournalIsNotAnEmptyJournal(){
  string path=System.IO.Path.GetFullPath("risk-latches.xml");
  Eq(0,SettingsStore.ReadLatches(path).Count);
  System.IO.Directory.CreateDirectory(path);
  try{
   bool refused=false;
   try{SettingsStore.ReadLatches(path);}catch(UnauthorizedAccessException){refused=true;}catch(System.IO.IOException){refused=true;}
   Eq(true,refused);
  }finally{System.IO.Directory.Delete(path);}
 }
 static void MalformedLatchRowsCannotDisappearOnSave(){
  string path=System.IO.Path.GetFullPath("malformed-latches.xml");
  foreach(string row in new[]{"<Locked account='A' reason='Daily loss'/>","<Lock account='' reason='Daily loss'/>"}){
   string xml="<Latches>"+row+"</Latches>";System.IO.File.WriteAllText(path,xml);
   bool refused=false;
   try{SettingsStore.SaveLatch(path,"B","Disconnected");}catch(System.IO.InvalidDataException){refused=true;}
   Eq(true,refused);Eq(xml,System.IO.File.ReadAllText(path));
  }
  System.IO.File.Delete(path);
 }
 static void Quantity() {
  Eq(3,RiskPolicy.Quantity(5,0.75)); Eq(0,RiskPolicy.Quantity(1,0.1));
  Eq(0,RiskPolicy.Quantity(5,-1)); Eq(0,RiskPolicy.Quantity(5,double.NaN)); Eq(0,RiskPolicy.Quantity(int.MaxValue,2));
 }

 static void SeqEq(string[] want,string[] got) { if(string.Join("|",want)!=string.Join("|",got)) throw new Exception("expected ["+string.Join("|",want)+"] got ["+string.Join("|",got)+"]"); }
 static void AccountSyncDiff() {
  var d=AccountSync.Diff(new[]{"Sim101","Sim102"},new[]{"Sim101","Sim102"});
  Eq(false,d.Changed);
  d=AccountSync.Diff(new[]{"Sim101"},new[]{"Sim101","Sim103","Sim102"});
  Eq(true,d.Changed); SeqEq(new[]{"Sim102","Sim103"},d.Added); SeqEq(new string[0],d.Removed);
  d=AccountSync.Diff(new[]{"Sim101","Sim102"},new[]{"Sim102"});
  Eq(true,d.Changed); SeqEq(new string[0],d.Added); SeqEq(new[]{"Sim101"},d.Removed);
  d=AccountSync.Diff(new[]{"Sim101","Sim102"},new[]{"sim101","Sim102"});
  Eq(true,d.Changed); // account names are case-sensitive in NinjaTrader; a case change is a different account
  d=AccountSync.Diff(null,new[]{"A","B"}); Eq(true,d.Changed); SeqEq(new[]{"A","B"},d.Added);
  d=AccountSync.Diff(new[]{"A"},null); Eq(true,d.Changed); SeqEq(new[]{"A"},d.Removed);
  d=AccountSync.Diff(new[]{"A","A"},new[]{"A"}); Eq(false,d.Changed); // duplicates never produce phantom changes
  d=AccountSync.Diff(new[]{"A",null,""},new[]{"A"}); Eq(false,d.Changed); // blank / null names ignored
 }
 static void ContractRollQuarterly() {
  // Quarterly equity-index / metal-less cycle: H M U Z = Mar Jun Sep Dec. Roll on the 8th trading-month rule is NOT assumed:
  // the helper returns the first quarterly month whose expiry month is >= the current month (conservative, user can override).
  Eq("MNQ 12-26",ContractRoll.Front("MNQ",new DateTime(2026,10,11)));
  Eq("MNQ 12-26",ContractRoll.Front("MNQ",new DateTime(2026,12,1)));
  Eq("MNQ 03-27",ContractRoll.Front("MNQ",new DateTime(2026,12,31).AddDays(1)));
  Eq("ES 03-26",ContractRoll.Front("ES",new DateTime(2026,1,5)));
  Eq("ES 06-26",ContractRoll.Front("ES",new DateTime(2026,4,2)));
  Eq("MES 09-26",ContractRoll.Front("MES",new DateTime(2026,7,31)));
  Eq("NQ 12-26",ContractRoll.Front("NQ",new DateTime(2026,10,11)));
  Eq(null,ContractRoll.Front("ZZZ",new DateTime(2026,10,11)));   // unknown root: refuse, never guess
  Eq(null,ContractRoll.Front("",new DateTime(2026,10,11)));
  Eq(null,ContractRoll.Front(null,new DateTime(2026,10,11)));
 }
 static void ContractInputNormalize() {
  var now=new DateTime(2026,10,11);
  Eq("MNQ 12-26",ContractRoll.Normalize("mnq",now));          // bare root -> front contract
  Eq("MNQ 12-26",ContractRoll.Normalize("  MNQ  ",now));
  Eq("MNQ 12-26",ContractRoll.Normalize("MNQ 12-26",now));    // already exact: unchanged
  Eq("MNQ 03-27",ContractRoll.Normalize("MNQ 03-27",now));    // an explicit different month is respected, never silently rolled
  Eq("MNQ 12-26",ContractRoll.Normalize("MNQ1226",now));      // compact form
  Eq("MNQ 12-26",ContractRoll.Normalize("MNQZ6",now));        // broker month-code form
  Eq("ES 06-27",ContractRoll.Normalize("ESM7",now));
  Eq(null,ContractRoll.Normalize("MNQ 13-26",now));           // impossible month
  Eq(null,ContractRoll.Normalize("MNQ 00-26",now));
  Eq(null,ContractRoll.Normalize("ZZZ",now));                 // unknown root
  Eq(null,ContractRoll.Normalize("",now));
  Eq(null,ContractRoll.Normalize(null,now));
  Eq(null,ContractRoll.Normalize("MNQ 12-26; DROP",now));      // junk after a valid prefix is refused, not truncated
 }

 static void AccountSyncDecision() {
  var same=AccountSync.Diff(new[]{"A"},new[]{"A"});
  var added=AccountSync.Diff(new[]{"A"},new[]{"A","B"});
  var removed=AccountSync.Diff(new[]{"A","B"},new[]{"A"});
  Eq(AccountSyncAction.None,AccountSync.Decide(same,false,false));
  Eq(AccountSyncAction.None,AccountSync.Decide(same,true,false));
  Eq(AccountSyncAction.Reload,AccountSync.Decide(added,false,false));           // idle + changed -> refresh the table
  Eq(AccountSyncAction.Reload,AccountSync.Decide(removed,false,false));
  Eq(AccountSyncAction.Notify,AccountSync.Decide(added,true,false));            // copying: never touch the table, only tell the user
  Eq(AccountSyncAction.Notify,AccountSync.Decide(removed,true,false));
  Eq(AccountSyncAction.Defer,AccountSync.Decide(added,false,true));             // user is mid-edit (grid / ratio draft): do not discard their typing
  Eq(AccountSyncAction.Notify,AccountSync.Decide(added,true,true));             // copying wins over editing
  Eq(AccountSyncAction.None,AccountSync.Decide(null,false,false));              // no diff -> nothing, never throws
 }
 // ---- Added after independent review of PR #21 (reviewer-written regression cases).
 static void RvDraftNeverPublishesNonFiniteOrOutOfRange(){
  foreach(var f in typeof(RiskSettings).GetFields()){
   if(f.FieldType!=typeof(double)&&f.FieldType!=typeof(int))continue;
   foreach(string bad in new[]{"NaN","Infinity","-Infinity","1e309","-1e309","-1","2147483648","1e-400"}){
    var d=new RiskSettingsDraft(new RiskSettings());bool ok=d.Set(f.Name,bad);
    var s=d.Settings;
    if(!ok){bool refused=false;try{d.Build(false);}catch(ArgumentException){refused=true;}Eq(true,refused);}
    Eq(true,s.Valid());
   }
  }
 }
 static void RvDraftMinusZeroAndStrictFields(){
  var d=new RiskSettingsDraft(new RiskSettings());
  Eq(false,d.Set("Ratio","-0"));Eq(false,d.Set("Ratio","0"));Eq(false,d.Set("MaxContracts","0"));Eq(false,d.Set("MaxContracts","1.0"));Eq(false,d.Set("Consistency","100.0000001"));
  Eq(true,d.HasErrors);
  bool refused=false;try{d.Build(false);}catch(ArgumentException){refused=true;}Eq(true,refused);
  foreach(var bad in new[]{new RiskSettings{Ratio=double.NaN},new RiskSettings{Target=double.PositiveInfinity},new RiskSettings{Loss=-1},new RiskSettings{Floor=double.NegativeInfinity},new RiskSettings{MaxContracts=0},new RiskSettings{Consistency=101},new RiskSettings{OnDivergence="Flatten"},new RiskSettings{Baseline=double.NaN},new RiskSettings{HighWater=double.NaN},new RiskSettings{BestDay=double.NaN},new RiskSettings{TotalProfit=double.PositiveInfinity}})Eq(false,bad.Valid());
 }
 static void RvDraftCultureIndependent(){
  var old=System.Threading.Thread.CurrentThread.CurrentCulture;
  try{
   foreach(string c in new[]{"de-DE","fr-FR","tr-TR","ar-SA"}){
    System.Threading.Thread.CurrentThread.CurrentCulture=new System.Globalization.CultureInfo(c);
    var d=new RiskSettingsDraft(new RiskSettings());
    Eq(true,d.Set("Ratio","0.5"));Eq(0.5,d.Settings.Ratio);Eq(false,d.Set("Target","0,5"));Eq(false,d.Set("Target","1,000"));Eq(true,d.Set("MaxContracts","12"));Eq("12",d.Text("MaxContracts"));
    Eq(true,d.Set("Target","1E2"));Eq(100.0,d.Settings.Target);
   }
  } finally{System.Threading.Thread.CurrentThread.CurrentCulture=old;}
 }
 static void RvDraftBuildAfterLoadWithInvalidRawStillRefuses(){
  var d=new RiskSettingsDraft(new RiskSettings());Eq(false,d.Set("Floor","abc"));
  d.Load(new RiskSettings{Floor=5});Eq(true,d.HasErrors);bool refused=false;try{d.Build(false);}catch(ArgumentException){refused=true;}Eq(true,refused);
  Eq(5.0,d.Settings.Floor);
 }
 static void RvDraftLoadedInvalidPresetCannotBuild(){
  var d=new RiskSettingsDraft(new RiskSettings());d.Load(new RiskSettings{Ratio=0,Consistency=500});
  Eq(false,d.HasErrors);bool refused=false;try{d.Build(false);}catch(ArgumentException){refused=true;}Eq(true,refused);
 }

 static void StartSummaryListsLeaderRatioAndExpectedQuantity() {
  var rows=new[]{
   new StartSummaryRow{Name="Lucid 0059",Ratio=1},
   new StartSummaryRow{Name="Tradeify 7695",Ratio=0.5},
   new StartSummaryRow{Name="Sim102",Ratio=0.3}};
  string s=DashboardChoices.StartSummary("Sim101","MES 12-26",2,rows,false);
  Eq(true,s.Contains("Leader: Sim101"));
  Eq(true,s.Contains("MES 12-26"));
  Eq(true,s.Contains("Lucid 0059  ratio 1  → 2 lots when the leader trades 2"));
  Eq(true,s.Contains("Tradeify 7695  ratio 0.5  → 1 lot when the leader trades 2"));
  Eq(true,s.Contains("Sim102  ratio 0.3  → 0 lots when the leader trades 2 — Ratio rounds to 0 lots (would NOT copy)"));
  Eq(false,s.Contains("DRY RUN"));
  Eq(true,DashboardChoices.StartSummary("Sim101","MES 12-26",2,rows,true).StartsWith("*** DRY RUN"));
  // never claims more than it knows
  Eq(true,DashboardChoices.StartSummary("L","I",1,new StartSummaryRow[0],false).Contains("No followers"));
  Eq(true,DashboardChoices.StartSummary(null,null,1,null,false).Contains("No followers"));
  Eq(true,DashboardChoices.StartSummary("L","I",1,new[]{new StartSummaryRow{Name="X",Ratio=double.NaN}},false).Contains("ratio invalid"));
 }
// Language table tests: appended to RiskTests (pure region only: Lang has no NinjaTrader or WPF dependency).
 static void LangEveryKeyHasThreeTranslations() {
  int n=0;
  foreach(var key in Lang.Keys) {
   var row=Lang.Row(key); n++;
   if(row==null||row.Length!=3) throw new Exception("row shape: "+key);
   for(int i=0;i<3;i++) {
    if(string.IsNullOrWhiteSpace(row[i])) throw new Exception("empty translation "+Lang.Codes[i+1]+": "+key);
    if(Holes(row[i])!=Holes(key)) throw new Exception("placeholder mismatch "+Lang.Codes[i+1]+": "+key);
   }
  }
  if(n<300) throw new Exception("language table unexpectedly small: "+n);
 }
 static string Holes(string s) {
  var list=new System.Collections.Generic.List<string>();
  for(int i=0;i<s.Length;i++) if(s[i]=='{'&&i+2<s.Length&&char.IsDigit(s[i+1])) { int j=s.IndexOf('}',i); if(j>0) { list.Add(s.Substring(i,j-i+1)); i=j; } }
  list.Sort(StringComparer.Ordinal); return string.Join(",",list);
 }
 static void LangSelection() {
  Lang.Set("en"); Eq("Locked",Lang.T("Locked"));
  Eq("zh",Lang.FromCulture("zh-TW")); Eq("zh",Lang.FromCulture("zh-HK")); Eq("ja",Lang.FromCulture("ja-JP")); Eq("ko",Lang.FromCulture("ko-KR")); Eq("en",Lang.FromCulture("fr-FR")); Eq("en",Lang.FromCulture(null));
  // NinjaTrader reports ui=en-US on a zh-TW machine (seen in the real VM); the OS display language must still win.
  Eq("zh",Lang.Detect("zh-HK","zh-TW","en-US")); Eq("zh",Lang.Detect("en-US","zh-TW","en-US")); Eq("ja",Lang.Detect("en-US","ja-JP","en-US")); Eq("ko",Lang.Detect("ko-KR","en-US","en-US"));
  Eq("en",Lang.Detect("en-US","en-GB","en-US")); Eq("en",Lang.Detect()); Eq("en",Lang.Detect(null,"")); Eq("zh",Lang.Detect("fr-FR","zh-TW","en-US"));
  // Engine messages added by the OCO-allocation work are translated through their {0} templates, not left in English.
  Lang.Set("zh");
  Eq(true,Lang.Show("Lucid 0059: leader exit refused — no independent exit capacity; existing protection retained. Use an explicit shared OCO for alternatives.").StartsWith("Lucid 0059：已拒絕主帳戶出場單"));
  Eq(true,Lang.Show("Certified OCO cancellation unresolved: provider timeout").EndsWith("provider timeout"));
  Eq(true,Lang.Show("Certified OCO cancellation unresolved: provider timeout").StartsWith("已認證的 OCO 取消"));
  Lang.Set("en");
  Lang.Set("xx"); Eq("en",Lang.Current);
  Lang.Set("ja"); Eq("ja",Lang.Current); Eq(false,Lang.T("Locked")=="Locked");
  Lang.Set("en");
 }
 static void LangUnknownTextFallsBackToEnglish() {
  string odd="Some sentence that is not in the table";
  foreach(var code in Lang.Codes) { Eq(odd,Lang.T(odd,code)); Eq(odd,Lang.Show(odd,code)); }
  Eq("",Lang.T(null)); Eq("",Lang.Show(null)); Eq("",Lang.Show(""));
 }
 static void LangTemplateRefill() {
  Lang.Set("zh");
  string s=Lang.F("Armed explicitly: {0} follower(s).",2);
  if(s.IndexOf("2",StringComparison.Ordinal)<0||s==("Armed explicitly: 2 follower(s).")) throw new Exception("template not translated/refilled: "+s);
  // A message built in English (as the engine stores it) is translated back through its template.
  string built="Armed explicitly: 3 follower(s).";
  string shown=Lang.Show(built,"zh");
  if(shown==built||shown.IndexOf("3",StringComparison.Ordinal)<0) throw new Exception("composite not translated: "+shown);
  Eq(Lang.F("Armed explicitly: {0} follower(s).",3),shown);
  // Nested: a dynamic part that is itself a known sentence is translated too.
  string nested=Lang.Show("Start refused: Already managing a session. Stop while flat first.","ja");
  if(nested.IndexOf("Already managing",StringComparison.Ordinal)>=0) throw new Exception("nested part not translated: "+nested);
  // A repeated hole must match the same text both times.
  Lang.Set("en");
 }
 static void LangDoesNotChangeEnglishDecisions() {
  // The English build text that other tests and the engine's decisions compare against must never depend on the picked language.
  foreach(var code in Lang.Codes) {
   Lang.Set(code);
   Eq(true,SettingsAdvice.For(new RiskSettings(){Ratio=0},"Follower",2).Length>0);
   Eq("Off",new RiskSettings().Consistency<=0?"Off":"x");
  }
  Lang.Set("en");
 }
 static void LangNoCantoneseInChinese() {
  const string cant="嘅唔咗喺係啲冇佢嚟哋";
  foreach(var key in Lang.Keys) { string zh=Lang.Row(key)[0]; foreach(char c in zh) if(cant.IndexOf(c)>=0) throw new Exception("colloquial Cantonese char '"+c+"' in zh: "+zh); }
 }
 // Confirmation windows: every kind is asked by default; the user may turn single kinds off; a risk warning (account not confirmed simulated) can never be turned off.
 static void ConfirmPrefsDefaultsAskEverything() {
  var none=ConfirmPrefs.Parse(null);
  foreach(var k in ConfirmPrefs.Kinds) Eq(true,ConfirmPrefs.MustAsk(k,none));
  Eq(4,ConfirmPrefs.Kinds.Length);
  // Unlock is the only explicit unlock path and can never be skipped.
  Eq(true,ConfirmPrefs.MustAsk("unlock",ConfirmPrefs.Parse(new[]{"skip=unlock"})));
  Eq(true,ConfirmPrefs.MustAsk("somethingElse",ConfirmPrefs.Parse(new[]{"skip=somethingElse"})));
 }
 static void ConfirmPrefsRoundTripAndUnknownLines() {
  var s=ConfirmPrefs.Parse(new[]{"# comment","skip=start"," skip = flatOne ","skip=bogus","ask=flatten","","garbage"});
  Eq(false,ConfirmPrefs.MustAsk("start",s));Eq(false,ConfirmPrefs.MustAsk("flatOne",s));
  Eq(true,ConfirmPrefs.MustAsk("flatten",s));Eq(true,ConfirmPrefs.MustAsk("unlock",s));
  Eq(false,s.Contains("bogus"));
  var again=ConfirmPrefs.Parse(ConfirmPrefs.Serialize(s));
  Eq(2,again.Count);Eq(true,again.Contains("start")&&again.Contains("flatOne"));
 }
 // Review 2026-10-14 DEFECT 1: the switch follows the button, not the row count. One highlighted row + "Flatten selected" = the Flatten switch.
 static void ConfirmPrefsKindFollowsTheButtonNotTheRowCount() {
  Eq("flatOne",ConfirmPrefs.KindFor("flatOne"));
  Eq("flatten",ConfirmPrefs.KindFor("flattenSelected"));
  Eq("flatten",ConfirmPrefs.KindFor("flattenManaged"));
  Eq("start",ConfirmPrefs.KindFor("start"));
  var onlyRowOff=ConfirmPrefs.Parse(new[]{"skip=flatOne"});
  Eq(true,ConfirmPrefs.MustAsk(ConfirmPrefs.KindFor("flattenSelected"),onlyRowOff));
  Eq("Flat (row)",ConfirmPrefs.Label("flatOne"));Eq("Flatten selected / managed",ConfirmPrefs.Label("flatten"));Eq("Start",ConfirmPrefs.Label("start"));
  Eq(false,Lang.Show("Confirmation turned off: Flat (row) (Unlock still requires confirmation)","zh").StartsWith("Confirmation"));
  Eq(false,Lang.Show("Confirmation skipped (turned off on the Settings tab): Start","zh").StartsWith("Confirmation"));
 }
 // Column prefs: hidden set round-trips; a hand-edited file can never hide a safety column; garbage lines are ignored.
 static void ColumnPrefsRoundTripAndSafetyColumnsNeverHidden() {
  var s=ColumnPrefs.Parse(new[]{"# c","hide=risk:Preset"," hide = copy:Bal ","hide=copy:Flat","hide=risk:St","show=copy:Acct","hide=risk:Tgt","hide=nogrid:Bal","show=risk:Cons","junk",""});
  // Defaults also hide risk:Preset/Cons/CCY/P/L (Settings fits 1160 px); show=risk:Cons reveals Cons again.
  Eq(5,s.Count);Eq(true,s.Contains("risk:Preset")&&s.Contains("copy:Bal")&&s.Contains("risk:Acct")&&s.Contains("risk:CCY")&&s.Contains("risk:P/L")&&!s.Contains("copy:Acct")&&!s.Contains("risk:Cons"));
  Eq(false,ColumnPrefs.Visible("risk","Preset",s));Eq(true,ColumnPrefs.Visible("risk","Cons",s));
  foreach(var k in new[]{"On","Ratio","Qty","State","Conn","Off","Flat"})Eq(false,ColumnPrefs.CanHide("copy",k));
  foreach(var k in new[]{"Tgt","DLL","Qty","St","Conn"})Eq(false,ColumnPrefs.CanHide("risk",k));
  // account name: hidden by default (no file / file without a show line), shown again by show=, and the choice round-trips
  Eq(true,ColumnPrefs.Parse(null).SetEquals(new[]{"copy:Acct","risk:Acct","risk:Preset","risk:Cons","risk:CCY","risk:P/L"}));Eq(true,ColumnPrefs.Parse(new[]{"hide=copy:Bal"}).Contains("copy:Acct"));
  Eq(true,ColumnPrefs.Parse(ColumnPrefs.Serialize(new System.Collections.Generic.HashSet<string>())).Count==0);
  Eq("Sim101",ColumnPrefs.DefaultAlias("Sim101"));Eq("Playback101",ColumnPrefs.DefaultAlias("Playback101"));Eq("FIRMAB..0001",ColumnPrefs.DefaultAlias("FIRMAB12345670001"));
  Eq("XYZ..0042",ColumnPrefs.DefaultAlias("XYZ09876543210042"));Eq("..6789",ColumnPrefs.DefaultAlias("1234567890123456789"));Eq("",ColumnPrefs.DefaultAlias(null));
  Eq(true,ColumnPrefs.Visible("copy","Flat",new System.Collections.Generic.HashSet<string>{"copy:Flat"}));
  var again=ColumnPrefs.Parse(ColumnPrefs.Serialize(s));Eq(5,again.Count);Eq(true,again.SetEquals(s));
 }
 // columns.txt missing (or a blank path) is the default hidden set. A readable file is still parsed, so show= can reveal one grid's account name.
 static void MissingColumnsFileUsesDefaults() {
  var want=new[]{"copy:Acct","risk:Acct","risk:Preset","risk:Cons","risk:CCY","risk:P/L"};
  Eq(true,ColumnPrefs.Load(null).SetEquals(want));
  Eq(true,ColumnPrefs.Load("").SetEquals(want));
  Eq(true,ColumnPrefs.Load(" ").SetEquals(want));
  string dir=Environment.GetEnvironmentVariable("TMPDIR");
  string missing=System.IO.Path.Combine(dir,"kinfx-columns-missing.txt");
  if(System.IO.File.Exists(missing))System.IO.File.Delete(missing);
  var absent=ColumnPrefs.Load(missing);
  Eq(true,absent.SetEquals(want));
  Eq(false,ColumnPrefs.Visible("copy","Acct",absent));Eq(false,ColumnPrefs.Visible("risk","Acct",absent));
  Eq(true,ColumnPrefs.Visible("copy","Bal",absent));
  string present=System.IO.Path.Combine(dir,"kinfx-columns.txt");
  System.IO.File.WriteAllLines(present,new[]{"show=copy:Acct","hide=copy:Bal"});
  var loaded=ColumnPrefs.Load(present);
  Eq(true,ColumnPrefs.Visible("copy","Acct",loaded));Eq(false,ColumnPrefs.Visible("risk","Acct",loaded));
  Eq(false,ColumnPrefs.Visible("copy","Bal",loaded));
  System.IO.File.WriteAllLines(present,new[]{"show=copy:Acct","show=risk:Acct"});
  Eq(true,ColumnPrefs.Load(present).SetEquals(new[]{"risk:Preset","risk:Cons","risk:CCY","risk:P/L"}));
  System.IO.File.WriteAllLines(present,new string[0]);
  Eq(true,ColumnPrefs.Load(present).SetEquals(want));
  System.IO.File.Delete(present);
 }
// ---- WP1 pure tests (instrument / roll) go here ----
static void ContractRollTableDriven() {
  // The known CME rollover dates (NinjaTrader 8.1.8.3) decide the front contract, not the 1st of the expiry month.
  Eq("MNQ 12-26",ContractRoll.Front("MNQ",new DateTime(2026,12,13)));
  Eq("MNQ 03-27",ContractRoll.Front("MNQ",new DateTime(2026,12,14)));
  Eq("ES 09-26",ContractRoll.Front("ES",new DateTime(2026,9,13)));
  Eq("ES 12-26",ContractRoll.Front("ES",new DateTime(2026,9,14)));
  Eq("NQ 03-27",ContractRoll.Front("NQ",new DateTime(2027,3,8)));
  Eq("NQ 06-27",ContractRoll.Front("NQ",new DateTime(2027,3,9)));
}
static void ContractRollNeverPicksMetals() {
  Eq(null,ContractRoll.Front("GC",new DateTime(2026,12,13)));
  Eq(null,ContractRoll.Front("SI",new DateTime(2026,12,13)));
  Eq(null,ContractRoll.Front("CL",new DateTime(2026,12,13)));
}
static void SilverExplicitMonthNormalizes() {
  Eq("SI 12-26",ContractRoll.Normalize("SIZ6",new DateTime(2026,10,11)));
  Eq("SI 12-26",ContractRoll.Normalize("SI 12-26",new DateTime(2026,10,11)));
  Eq("SIL 03-27",ContractRoll.Normalize("SILH7",new DateTime(2026,10,11)));
}
static void ContractRollEstimatedFallback() {
  var after=new DateTime(2027,10,1);
  Eq(true,InstrumentCatalog.IsEstimated("MNQ",after));
  Eq("MNQ 12-27",ContractRoll.Front("MNQ",after));
  Eq(false,InstrumentCatalog.IsEstimated("MNQ",new DateTime(2026,10,11)));
  Eq(false,InstrumentCatalog.IsEstimated("GC",after));
}
static void NtVersionNotice() {
  Eq("",NtVersion.Notice("8.1.9.3"));
  Eq("",NtVersion.Notice(""));
  Eq("",NtVersion.Notice(null));
  Eq(true,NtVersion.Notice("8.1.8.2").Contains("not the tested version"));
}
static void InstrumentCatalogListsAllRoots() {
  var seen=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
  foreach(var e in InstrumentCatalog.Items)if(e.Root!=null)seen.Add(e.Root);
  Eq(14,seen.Count);
  foreach(var w in new[]{"MNQ","NQ","MES","ES","MYM","YM","M2K","RTY","MGC","GC","SIL","SI","MCL","CL"})Eq(true,seen.Contains(w));
}
static void InstrumentCatalogRecentValidatedAndCapped() {
  var list=InstrumentCatalog.Build(new[]{"MNQ","bogus","ES","MNQ","NQ","MES","YM","RTY"});
  Eq("Recent",list[0].Description);Eq(true,list[0].Header);
  int n=0;for(int i=1;i<list.Length&&!list[i].Header;i++)n++;
  Eq(5,n);
  Eq("MNQ",list[1].Root);Eq("ES",list[2].Root);Eq("NQ",list[3].Root);Eq("MES",list[4].Root);Eq("YM",list[5].Root);
}
//
// ---- WP2 pure tests (monitor summary) go here ----
static void MonitorSummaryUnprotectedLots() {
 Eq(0,MonitorSummary.UnprotectedLots(null));
 Eq(0,MonitorSummary.UnprotectedLots(""));
 Eq(0,MonitorSummary.UnprotectedLots("Coverage not established"));
 Eq(2,MonitorSummary.UnprotectedLots("Late fill — 2 lots UNPROTECTED — check now"));
 Eq(1,MonitorSummary.UnprotectedLots("1 lot UNPROTECTED (no protective exit working)"));
 Eq(2,MonitorSummary.UnprotectedLots("2 lot unprotected")); // case-insensitive
 Eq(5,MonitorSummary.UnprotectedLots("3 lots UNPROTECTED and 2 lots UNPROTECTED"));
 Eq(0,MonitorSummary.UnprotectedLots("12 lots protected, no unprotected"));
}
static void MonitorSummarySumFinite() {
 Eq(0.0,MonitorSummary.SumFinite(null));
 Eq(0.0,MonitorSummary.SumFinite(new double[0]));
 Eq(6.0,MonitorSummary.SumFinite(new[]{1.0,2.0,3.0}));
 Eq(3.0,MonitorSummary.SumFinite(new[]{1.0,double.NaN,2.0,double.PositiveInfinity}));
 Eq(0.0,MonitorSummary.SumFinite(new[]{double.NaN,double.NegativeInfinity}));
}
static void MonitorSummarySingleCurrency() {
 Eq(null,MonitorSummary.SingleCurrency(null));
 Eq(null,MonitorSummary.SingleCurrency(new string[0]));
 Eq("USD",MonitorSummary.SingleCurrency(new[]{"USD","USD",""}));
 Eq("USD",MonitorSummary.SingleCurrency(new[]{" USD "}));
 Eq(null,MonitorSummary.SingleCurrency(new[]{"USD","EUR"}));
 Eq(null,MonitorSummary.SingleCurrency(new[]{"USD","usd"})); // case-sensitive: mixed
 // Money shows the symbol, never the NinjaTrader enum name (user: "US DOLLAR 唔洗加，落個符號就得").
 Eq("-$12,152.80",MonitorSummary.Money(-12152.8,"UsDollar"));
 Eq("$1,250,000.00",MonitorSummary.Money(1250000,"USD"));
 Eq("$0.00",MonitorSummary.Money(-0.001,"UsDollar")); // no "-$0.00"
 Eq("\u20AC5.00",MonitorSummary.Money(5,"Euro"));
 Eq("HK$5.00",MonitorSummary.Money(5,"HongKongDollar"));
 Eq("CNY -5.00",MonitorSummary.Money(-5,"ChinaYuan")); // no symbol: ISO code, never the enum name and never pretend it is $
 Eq("CHF 5.00",MonitorSummary.Money(5,"SwissFranc"));
 Eq("XYZ 5.00",MonitorSummary.Money(5,"XYZ")); // unknown name shown as it is
 Eq("CHF",MonitorSummary.IsoCode("SwissFranc"));Eq("XYZ",MonitorSummary.IsoCode("XYZ"));Eq("",MonitorSummary.IsoCode(null));
 Eq("5.00",MonitorSummary.Money(5,""));
 Eq("\u2014",MonitorSummary.Money(double.NaN,"UsDollar"));
}
//
//
//
//
// ---- WP3 pure tests (log classifier / export) go here ----
static void RefollowAndBoundaryRules() {
 Eq(true,Refollow.Eligible(true,false,false,false,true,0));
 Eq(false,Refollow.Eligible(false,false,false,false,true,0)); // user OFF is never offered
 Eq(false,Refollow.Eligible(true,true,false,false,true,0));
 Eq(false,Refollow.Eligible(true,false,true,false,true,0));
 Eq(false,Refollow.Eligible(true,false,false,true,true,0));
 Eq(false,Refollow.Eligible(true,false,false,false,false,0));
 Eq(false,Refollow.Eligible(true,false,false,false,true,1));
 Eq(false,Refollow.Eligible(true,false,false,false,true,-2));
 Eq(true,Refollow.Auto(true,false,true,false,false,false,true,0,0));
 Eq(false,Refollow.Auto(false,false,true,false,false,false,true,0,0)); // opt-in required
 Eq(false,Refollow.Auto(true,false,true,false,false,false,true,0,1));  // leader must be flat
 Eq(false,Refollow.Auto(true,false,true,false,false,false,true,1,0));
 Eq(false,Refollow.Auto(true,true,true,false,false,false,true,0,0));   // review 5: a hand Flat is never auto re-followed
 Eq(true,Refollow.Eligible(true,false,false,false,true,0));            // ... the manual button still offers it (with a confirmation)
 Eq("pause",BoundaryMode.Parse(null));Eq("pause",BoundaryMode.Parse(""));Eq("pause",BoundaryMode.Parse("x"));Eq("notify",BoundaryMode.Parse("notify"));
 Eq(true,new RiskSettings().AutoRefollow);
 var x=SettingsStore.ToXml(new[]{new SavedAccount{Name="A",Settings=new RiskSettings{AutoRefollow=true}}},"MES 12-26","Central Standard Time",17);
 Eq(true,SettingsStore.FromXml(x)[0].Settings.AutoRefollow);
}
static void AutoRefollowGateWaitsForEntries() {
 var g=new AutoRefollowGate();var A=new[]{"A"};
 Eq(1,g.Take(1,true,A,A).Length);                 // first close: one attempt
 Eq(0,g.Take(1,true,A,A).Length);                 // never every tick
 Eq(0,g.Take(1,true,new string[0],new string[0]).Length);Eq(1,g.Take(1,true,A,A).Length); // re-opened then closed again: fresh attempt
 var p=new AutoRefollowGate();
 Eq(0,p.Take(1,false,A,A).Length);Eq(0,p.Take(1,false,A,A).Length); // paused: wait, do not spend the attempt
 Eq(1,p.Take(1,true,A,A).Length);                 // review 4 MEDIUM-1: after Resume the still-closed follower is re-followed
 Eq(0,p.Take(1,true,A,A).Length);
 Eq(0,p.Take(1,false,A,A).Length);Eq(1,p.Take(1,true,A,A).Length);  // pause/resume again: one more attempt
 Eq(1,p.Take(2,true,A,A).Length);                 // new session resets
 Eq(0,new AutoRefollowGate().Take(1,true,null,null).Length);
}
static void NotifyPrefsAndDecide() {
 // Off until an address is entered; defaults lock/error/limit/disconnect once it is.
 var d=NotifyPrefs.Defaults();Eq(false,d.Enabled);d.To="me@example.com";Eq(false,d.Enabled);d.EmailEnabled=true;Eq(true,d.Enabled);Eq(false,d.On.Contains(NotifyPrefs.Boundary));
 foreach(var bad in new[]{"","  ","me","me@","@x.com","a@b","a@b.","a b@c.com","a@b.com,c@d.com","a@@b.com","a@b.com\nBcc: x@y.com"})Eq(false,NotifyPrefs.IsAddress(bad));
 Eq(true,NotifyPrefs.IsAddress("trader.one+kinfx@mail.example.co"));
 var p=NotifyPrefs.Parse(new[]{"# c","email=1","to=me@example.com","on=lock","on=boundary","on=bogus","junk"});
 Eq("me@example.com",p.To);Eq(2,p.On.Count);Eq(true,p.On.Contains("lock")&&p.On.Contains("boundary"));
 var r=NotifyPrefs.Parse(NotifyPrefs.Serialize(p));Eq(p.To,r.To);Eq(true,r.On.SetEquals(p.On));
 var none=NotifyPrefs.Parse(new[]{"to=me@example.com","none="});Eq(0,none.On.Count);Eq(false,none.Enabled);
 Eq(true,NotifyPrefs.Parse(NotifyPrefs.Serialize(none)).On.Count==0);
 Eq("",NotifyPrefs.Parse(new[]{"to=bad address"}).To);
 Eq(4,NotifyPrefs.Parse(null).On.Count);
 // Which lines mail
 var names=new[]{"Sim101","PropSimFollower1"};
 Func<string,LogLine> L=m=>{var x=LogClassifier.Classify(m,names);x.Time=new DateTime(2026,10,16,10,0,0);return x;};
 Eq("lock",NotifyPrefs.KindOf(L("PropSimFollower1 LOCK: Follower order rejected. Coverage not established; manual reconciliation may be required.")));
 Eq("limit",NotifyPrefs.KindOf(L("PropSimFollower1 LOCK: Daily loss. Local guard only; coverage not established.")));
 Eq("limit",NotifyPrefs.KindOf(L("PropSimFollower1 LOCK: Target hit. Local guard only; coverage not established.")));
 Eq("disconnect",NotifyPrefs.KindOf(L("PropSimFollower1 LOCK: Leader disconnected — no catch-up. Coverage not established; manual reconciliation may be required.")));
 Eq("error",NotifyPrefs.KindOf(L("ENGINE ERROR: boom")));
 Eq("boundary",NotifyPrefs.KindOf(L("Trading-day boundary Central Standard Time 17:00 (DST aware). New entries paused. Baseline / latch NOT auto-reset. Confirm new baseline and unlock while flat.")));
 Eq(null,NotifyPrefs.KindOf(L("COPY PropSimFollower1 Buy 1 Market")));
 Eq(null,NotifyPrefs.KindOf(L("Start refused: no follower")));
 Eq(null,NotifyPrefs.KindOf(L("Settings saved; startup stays disarmed.")));
 Eq(null,NotifyPrefs.KindOf(null));
 // Decide: masked, rate-limited per kind+account, summary of suppressed
 var s1=NotifyPrefs.Parse(new[]{"email=1","to=me@example.com"});var lim=new NotifyPrefs.Limiter();var t0=new DateTime(2026,10,16,10,0,0);
 var lk=L("PropSimFollower1 LOCK: Follower order rejected. Coverage not established; manual reconciliation may be required.");
 var m1=NotifyPrefs.Decide(s1,lim,lk,names,t0);
 Eq(true,m1!=null&&m1.Subject=="KINFX Trade Copier: Account locked");
 Eq(true,m1.Body.IndexOf("PropSimFollower1",StringComparison.Ordinal)<0&&m1.Body.Contains("ACCOUNT-2"));
 Eq(true,m1.Body.Contains("never means an order was sent"));
 Eq(null,NotifyPrefs.Decide(s1,lim,lk,names,t0.AddMinutes(5)));
 Eq(null,NotifyPrefs.Decide(s1,lim,lk,names,t0.AddMinutes(9)));
 var m2=NotifyPrefs.Decide(s1,lim,lk,names,t0.AddMinutes(10));Eq(true,m2!=null&&m2.Body.Contains("2 more alert(s) were rate-limited"));
 var other=L("Sim101 LOCK: Follower order rejected. Coverage not established; manual reconciliation may be required.");
 Eq(true,NotifyPrefs.Decide(s1,lim,other,names,t0.AddMinutes(10))!=null);
 Eq(null,NotifyPrefs.Decide(s1,lim,L("Trading-day boundary Central Standard Time 17:00 (DST aware). New entries paused. Baseline / latch NOT auto-reset. Confirm new baseline and unlock while flat."),names,t0));
 Eq(null,NotifyPrefs.Decide(NotifyPrefs.Defaults(),new NotifyPrefs.Limiter(),lk,names,t0));
 var cap=new NotifyPrefs.Limiter();int sentN=0;var e1=L("ENGINE ERROR: x");
 for(int i=0;i<60;i++){var ln=L("ENGINE ERROR: e"+i);ln.Account="A"+i;if(NotifyPrefs.Decide(s1,cap,ln,names,t0.AddSeconds(i))!=null)sentN++;}
 Eq(20,sentN);
 Eq(true,NotifyPrefs.Decide(s1,cap,e1,names,t0.AddHours(1).AddSeconds(30))!=null);
}
static void LogClassifierRules() {
 var names=new[]{"Sim101","Sim102","LFE1","LFE10"};
 LogLine l;
 l=LogClassifier.Classify("Sim101 LOCK: Target hit. Coverage not established; manual reconciliation may be required.",names);
 Eq("Lock",l.Level); Eq("Lock",l.Category); Eq("Sim101",l.Account);
 Eq("Lock",LogClassifier.Classify("Coverage not established; LOCK pending manual recovery.",names).Level);
 Eq("Error",LogClassifier.Classify("ENGINE ERROR: boom",names).Level);
 // Review 2: a line logged at 23:59:59 and flushed after midnight must stay in its own day's file.
 { var a1=LogClassifier.Classify("late line",names);a1.Time=new DateTime(2026,10,16,23,59,59);
   var b1=LogClassifier.Classify("early line",names);b1.Time=new DateTime(2026,10,17,0,0,1);
   var c1=LogClassifier.Classify("late two",names);c1.Time=new DateTime(2026,10,16,23,59,59,900);
   var files=LogClassifier.DailyFiles(new[]{a1,b1,c1});
   Eq(2,files.Count);Eq("kinfx-20261016.log",files[0].Key);Eq("kinfx-20261017.log",files[1].Key);
   Eq(true,files[0].Value.Contains("late line")&&files[0].Value.Contains("late two")&&!files[0].Value.Contains("early line"));
   Eq(true,files[1].Value.StartsWith("2026-10-17 00:00:01  ")&&files[1].Value.Contains("early line"));
   Eq(0,LogClassifier.DailyFiles(null).Count); }
 Eq("Error",LogClassifier.Classify("PROVIDER DISPATCH ERROR: boom",names).Level);
 Eq("Error",LogClassifier.Classify("PROVIDER COMPLETION ERROR: boom",names).Level);
 Eq("Error",LogClassifier.Classify("PERSISTENCE ERROR — boom",names).Level);
 Eq("Error",LogClassifier.Classify("DURABLE LATCH WRITE FAILED: boom",names).Level);
 Eq("Error",LogClassifier.Classify("FLATTEN FAILED boom",names).Level);
 Eq("Error",LogClassifier.Classify("UI action failed: boom",names).Level);
 Eq("Order",LogClassifier.Classify("COPY Sim101 Buy 2 MKT",names).Level);
 Eq("Order",LogClassifier.Classify("DRY RUN would send to Sim101: provider call",names).Level);
 Eq("Order",LogClassifier.Classify("Flatten request: Sim101 / MES 12-26",names).Level);
 Eq("Order",LogClassifier.Classify("Flat requested for 2 follower account(s); other accounts keep copying.",names).Level);
 Eq("Warn",LogClassifier.Classify("Start refused: missing leader.",names).Level);
 Eq("Warn",LogClassifier.Classify("Refresh blocked while managing a session.",names).Level);
 Eq("Warn",LogClassifier.Classify("LIVE BLOCKED in v0.2.",names).Level);
 Eq("Warn",LogClassifier.Classify("Instrument \"ZZZ\" not recognised.",names).Level);
 Eq("Warn",LogClassifier.Classify("Trading-day boundary Central Standard Time 17:00 (DST aware).",names).Level);
 Eq("Warn",LogClassifier.Classify("Confirmation skipped (turned off on the Settings tab): Start",names).Level);
 Eq("Warn",LogClassifier.Classify("Settings NOT saved: boom",names).Level);
 Eq("Info",LogClassifier.Classify("Armed explicitly: 3 follower(s).",names).Level);
 Eq("Info",LogClassifier.Classify("Settings saved; startup stays disarmed.",names).Level);
 Eq("Session",LogClassifier.Classify("Armed explicitly: 3 follower(s).",names).Category);
 Eq("Session",LogClassifier.Classify("Start refused: missing leader.",names).Category);
 Eq("Settings",LogClassifier.Classify("Settings NOT saved: boom",names).Category);
 Eq("Settings",LogClassifier.Classify("Confirmed unlock: Sim101; still disarmed.",names).Category);
 Eq("Accounts",LogClassifier.Classify("Account list updated: +Sim102",names).Category);
 Eq("General",LogClassifier.Classify("Some ordinary note.",names).Category);
 Eq("Order",LogClassifier.Classify("COPY Sim101 Buy 2 MKT",names).Category);
 Eq("LFE10",LogClassifier.Classify("COPY LFE10 Buy 2 MKT",names).Account);
 Eq("LFE1",LogClassifier.Classify("COPY LFE1 Buy 2 MKT",names).Account);
 Eq("",LogClassifier.Classify("no account here",names).Account);
 Eq("",LogClassifier.Classify("x",null).Account);
 Eq("Info",LogClassifier.Classify(null,names).Level);
}
static void LogExportMask() {
 Eq("ACCOUNT-1",LogExport.Mask("Sim101",new[]{"Sim101"}));
 Eq("ACCOUNT-1 and ACCOUNT-2",LogExport.Mask("Sim101 and Sim102",new[]{"Sim101","Sim102"}));
 Eq("ACCOUNT-1",LogExport.Mask("LFE1",new[]{"LFE1","LFE10"}));
 Eq("ACCOUNT-2",LogExport.Mask("LFE10",new[]{"LFE1","LFE10"}));
 Eq("ACCOUNT-2x",LogExport.Mask("LFE10x",new[]{"LFE1","LFE10"}));
 Eq("no accounts",LogExport.Mask("no accounts",new[]{"Sim101"}));
 Eq("",LogExport.Mask(null,new[]{"Sim101"}));
 Eq("Sim101",LogExport.Mask("Sim101",null));
 Eq("ACCOUNT-1 ACCOUNT-2",LogExport.Mask("A B",new[]{"A","B","A"}));
 Eq("x",LogExport.Mask("x",new string[0]));
}
 static readonly DateTime ConsistencyNow=new DateTime(2026,10,14,8,0,0,DateTimeKind.Utc);
 static PositionSnap ConsistencySnap(int qty,double avg,bool hasAvg,string instrument="MNQ 12-26",double ratio=1,int max=10,long version=1,DateTime? read=null,DateTime? evidence=null,bool connected=true,bool contracts=true)
 {
  var t=read??ConsistencyNow;
  // Settled rows sit outside the report window. Grace cases pass EvidenceUtc themselves.
  var seen=evidence??(t==DateTime.MinValue?t:t-PositionConsistency.ReportGrace-TimeSpan.FromTicks(1));
  return new PositionSnap{Instrument=instrument,SignedQuantity=qty,HasAveragePrice=hasAvg,AveragePrice=avg,Connected=connected,ContractsVerified=contracts,EvidenceVersion=version,EvidenceUtc=seen,ReadUtc=t,Ratio=ratio,MaxContracts=max};
 }
 static PositionConsistencyResult ConsistencyEval(PositionSnap leader,PositionSnap follower,double tick=0.25,int threshold=1,DateTime? now=null,int graceSeconds=3)
 {
  return PositionConsistency.Evaluate(leader,follower,tick,threshold,now??ConsistencyNow,TimeSpan.FromSeconds(graceSeconds));
 }
 static void NullDelta(int? value){ if(value.HasValue) throw new Exception("expected no delta, got "+value.Value); }
 // Kills mutants that collapse price into qty, ignore ratio/side, treat missing data as zero, or skip the report grace.
 static void PositionConsistencyRules()
 {
  var match=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,100,true));
  Eq(PositionConsistencyStatus.QtyMatch,match.Status); Eq(0,match.QtyDelta); Eq("avg 0t",match.Badge); Eq(0,match.PriceDeltaTicks); Eq(0,match.AdverseTicks);
  var within=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,100.25,true),0.25,1);
  Eq(PositionConsistencyStatus.QtyMatch,within.Status); Eq(1,within.PriceDeltaTicks); Eq("avg +1t adverse",within.Badge);
  var boundary=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,100.50,true),0.25,2);
  Eq(PositionConsistencyStatus.QtyMatch,boundary.Status); Eq(2,boundary.PriceDeltaTicks);
  var over=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,100.75,true),0.25,2);
  Eq(PositionConsistencyStatus.PriceDiverge,over.Status); Eq(3,over.PriceDeltaTicks); Eq(3,over.AdverseTicks);
  var favorable=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,99.50,true),0.25,1);
  Eq(PositionConsistencyStatus.PriceDiverge,favorable.Status); Eq(-2,favorable.PriceDeltaTicks); Eq(-2,favorable.AdverseTicks); Eq(false,favorable.Badge.Contains("adverse"));
  var shortMatch=ConsistencyEval(ConsistencySnap(-3,200,true),ConsistencySnap(-3,200,true));
  Eq(PositionConsistencyStatus.QtyMatch,shortMatch.Status); Eq(0,shortMatch.QtyDelta);
  var shortAdverse=ConsistencyEval(ConsistencySnap(-3,200,true),ConsistencySnap(-3,199.50,true),0.25,1);
  Eq(PositionConsistencyStatus.PriceDiverge,shortAdverse.Status); Eq(-2,shortAdverse.PriceDeltaTicks); Eq(2,shortAdverse.AdverseTicks); Eq(true,shortAdverse.Badge.Contains("adverse")); Eq(PositionConsistencyStatus.QtyDiverge!=shortAdverse.Status,true);
  var scaled=ConsistencyEval(ConsistencySnap(4,100,true),ConsistencySnap(2,100,true,ratio:0.5));
  Eq(PositionConsistencyStatus.QtyMatch,scaled.Status); Eq(2,scaled.ExpectedQuantity); Eq(0,scaled.QtyDelta);
  var notForced=ConsistencyEval(ConsistencySnap(4,100,true),ConsistencySnap(4,100,true,ratio:0.5));
  Eq(PositionConsistencyStatus.QtyDiverge,notForced.Status); Eq(2,notForced.QtyDelta); Eq(PositionConsistencyStatus.PriceDiverge!=notForced.Status,true);
  var capped=ConsistencyEval(ConsistencySnap(10,100,true),ConsistencySnap(4,100,true,ratio:1,max:4));
  Eq(PositionConsistencyStatus.QtyMatch,capped.Status); Eq(4,capped.ExpectedQuantity);
  var overCap=ConsistencyEval(ConsistencySnap(10,100,true),ConsistencySnap(5,100.50,true,ratio:1,max:4),0.25,1);
  Eq(PositionConsistencyStatus.QtyDiverge,overCap.Status); Eq(1,overCap.QtyDelta); Eq(2,overCap.PriceDeltaTicks); Eq(true,overCap.Badge.StartsWith("qty+1")); Eq(true,overCap.Badge.Contains("avg"));
  var opposite=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(-2,100,true));
  Eq(PositionConsistencyStatus.QtyDiverge,opposite.Status); Eq(-4,opposite.QtyDelta);
  var followerFlat=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(0,0,false));
  Eq(PositionConsistencyStatus.QtyDiverge,followerFlat.Status); Eq(-2,followerFlat.QtyDelta); Eq("qty-2",followerFlat.Badge); NullDelta(followerFlat.PriceDeltaTicks); Eq(false,followerFlat.Badge.Contains("0t"));
  var both=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(1,100.50,true),0.25,1);
  Eq(PositionConsistencyStatus.QtyDiverge,both.Status); Eq(-1,both.QtyDelta); Eq(2,both.PriceDeltaTicks); Eq(PositionConsistencyStatus.PriceDiverge!=both.Status,true);
  var roundedZero=ConsistencyEval(ConsistencySnap(1,100,true),ConsistencySnap(0,0,false,ratio:0.1));
  Eq(PositionConsistencyStatus.QtyMatch,roundedZero.Status); Eq("qty 0",roundedZero.Badge); NullDelta(roundedZero.PriceDeltaTicks);
  Eq(2,PositionConsistency.ExpectedSignedQuantity(4,0.5,10)); Eq(-3,PositionConsistency.ExpectedSignedQuantity(-3,1,10)); Eq(4,PositionConsistency.ExpectedSignedQuantity(10,1,4));
 }
 static void OppositePositionsHaveNoComparablePrice(){
  foreach(int side in new[]{1,-1}){
   var leader=ConsistencySnap(2*side,100,true);var follower=ConsistencySnap(-2*side,102,true);
   var drift=ConsistencyEval(leader,follower);
   Eq(PositionConsistencyStatus.QtyDiverge,drift.Status);Eq(-4*side,drift.QtyDelta);
   NullDelta(drift.PriceDeltaTicks);NullDelta(drift.AdverseTicks);Eq(false,drift.Badge.Contains("avg"));
   follower.PlannedQuantity=follower.SignedQuantity;
   var owned=ConsistencyEval(leader,follower);
   Eq(PositionConsistency.ReasonNotComparable,owned.Reason);NullDelta(owned.PriceDeltaTicks);
  }
 }
 static void FixedModeDriftRequiresOwnedQuantity()
 {
  var leader=ConsistencySnap(4,100,true);
  var follower=ConsistencySnap(6,100,true);
  follower.Sizing=new RiskSettings{SizingMode="Fixed",FixedQuantity=3,MaxContracts=10};
  var detached=ConsistencyEval(leader,follower);
  Eq(PositionConsistencyStatus.Unavailable,detached.Status); Eq(PositionConsistency.ReasonNotComparable,detached.Reason);
  NullDelta(detached.ExpectedQuantity); NullDelta(detached.QtyDelta);
  leader.EvidenceUtc=ConsistencyNow;
  Eq(PositionConsistency.ReasonNotComparable,ConsistencyEval(leader,follower).Reason);
  follower.PlannedQuantity=6;
  var attached=ConsistencyEval(leader,follower);
  Eq(PositionConsistencyStatus.QtyMatch,attached.Status); Eq(6,attached.ExpectedQuantity);
  follower.SignedQuantity=3;
  leader.EvidenceUtc=ConsistencyNow.AddSeconds(-4);
  var drift=ConsistencyEval(leader,follower);
  Eq(PositionConsistencyStatus.QtyDiverge,drift.Status); Eq(-3,drift.QtyDelta);
 }
 static void PositionConsistencyUnknownData()
 {
  var none=PositionConsistency.Evaluate(null,ConsistencySnap(1,100,true),0.25,1);
  Eq(PositionConsistencyStatus.Unavailable,none.Status); Eq(PositionConsistency.Dash,none.Badge); NullDelta(none.QtyDelta); NullDelta(none.PriceDeltaTicks); Eq(PositionConsistency.ReasonNotComparable,none.Reason);
  var missingContract=ConsistencyEval(ConsistencySnap(2,100,true,contracts:false),ConsistencySnap(2,100,true));
  Eq(PositionConsistencyStatus.Unavailable,missingContract.Status); Eq(PositionConsistency.NotAvailable,missingContract.Badge); Eq(PositionConsistency.ReasonContract,missingContract.Reason); NullDelta(missingContract.PriceDeltaTicks);
  Eq(false,PositionConsistency.ContractsReady(false,false)); Eq(false,PositionConsistency.ContractsReady(true,false)); Eq(false,PositionConsistency.ContractsReady(false,true)); Eq(true,PositionConsistency.ContractsReady(true,true));
  foreach(double bad in new[]{0d,-0.25d,double.NaN,double.PositiveInfinity})
  {
   var tick=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,100,true),bad,1);
   Eq(PositionConsistencyStatus.Unavailable,tick.Status); Eq(PositionConsistency.Dash,tick.Badge); Eq(PositionConsistency.ReasonTick,tick.Reason); NullDelta(tick.PriceDeltaTicks); Eq(false,tick.Badge.Contains("0t"));
  }
  var missingAvg=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,0,false));
  Eq(PositionConsistencyStatus.Unavailable,missingAvg.Status); Eq(PositionConsistency.Dash,missingAvg.Badge); Eq(PositionConsistency.ReasonAvgMissing,missingAvg.Reason); NullDelta(missingAvg.QtyDelta); NullDelta(missingAvg.PriceDeltaTicks);
  var qtyOnly=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(1,0,false));
  Eq(PositionConsistencyStatus.QtyDiverge,qtyOnly.Status); Eq(-1,qtyOnly.QtyDelta); NullDelta(qtyOnly.PriceDeltaTicks); Eq(false,qtyOnly.Badge.Contains("0"));
  var leaderFlat=ConsistencyEval(ConsistencySnap(0,0,false),ConsistencySnap(2,100,true));
  Eq(PositionConsistencyStatus.Unavailable,leaderFlat.Status); Eq(PositionConsistency.Dash,leaderFlat.Badge); Eq(PositionConsistency.ReasonLeaderFlat,leaderFlat.Reason); NullDelta(leaderFlat.QtyDelta); Eq(false,leaderFlat.Badge.Contains("0"));
  var bothFlat=ConsistencyEval(ConsistencySnap(0,0,false),ConsistencySnap(0,0,false));
  Eq(PositionConsistency.ReasonLeaderFlat,bothFlat.Reason); Eq(PositionConsistency.Dash,bothFlat.Badge);
  var mismatch=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,100,true,instrument:"MES 12-26"));
  Eq(PositionConsistency.ReasonInstrument,mismatch.Reason); Eq(PositionConsistency.Dash,mismatch.Badge); NullDelta(mismatch.PriceDeltaTicks);
  var blank=ConsistencyEval(ConsistencySnap(2,100,true,instrument:""),ConsistencySnap(2,100,true,instrument:""));
  Eq(PositionConsistency.ReasonInstrument,blank.Reason);
  var badScale=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,100,true,ratio:double.NaN,max:0));
  Eq(PositionConsistency.ReasonScale,badScale.Reason); Eq(PositionConsistency.Dash,badScale.Badge);
  var badThreshold=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,100,true),0.25,-1);
  Eq(PositionConsistencyStatus.Unavailable,badThreshold.Status); Eq(PositionConsistency.Dash,badThreshold.Badge);
  var baseline=PositionConsistency.LeaderBaseline();
  Eq(PositionConsistency.Dash,baseline.Badge); Eq(PositionConsistency.ReasonLeaderBaseline,baseline.Reason); NullDelta(baseline.QtyDelta);
 }
 static void PositionConsistencyGraceAndReconnect()
 {
  // Follower private version is already ahead, and its own stamp is newer, but the copy qty has not arrived.
  var lagged=ConsistencyEval(ConsistencySnap(2,100,true,version:2,evidence:ConsistencyNow.AddSeconds(-1)),ConsistencySnap(1,100,true,version:12,evidence:ConsistencyNow),0.25,1);
  Eq(PositionConsistencyStatus.WaitingReports,lagged.Status); Eq("wait",lagged.Badge); NullDelta(lagged.QtyDelta); Eq(PositionConsistencyStatus.QtyDiverge!=lagged.Status,true);
  var matched=ConsistencyEval(ConsistencySnap(2,100,true,version:2,evidence:ConsistencyNow),ConsistencySnap(2,100,true,version:12,evidence:ConsistencyNow),0.25,1);
  Eq(PositionConsistencyStatus.QtyMatch,matched.Status); Eq(0,matched.QtyDelta); Eq(PositionConsistencyStatus.WaitingReports!=matched.Status,true);
  var scaledWait=ConsistencyEval(ConsistencySnap(4,100,true,version:2,evidence:ConsistencyNow),ConsistencySnap(1,100,true,version:15,evidence:ConsistencyNow,ratio:0.5),0.25,1);
  Eq(PositionConsistencyStatus.WaitingReports,scaledWait.Status); Eq("wait",scaledWait.Badge); NullDelta(scaledWait.QtyDelta);
  var scaledMatch=ConsistencyEval(ConsistencySnap(4,100,true,version:2,evidence:ConsistencyNow),ConsistencySnap(2,100,true,version:15,evidence:ConsistencyNow,ratio:0.5),0.25,1);
  Eq(PositionConsistencyStatus.QtyMatch,scaledMatch.Status); Eq(2,scaledMatch.ExpectedQuantity); Eq(0,scaledMatch.QtyDelta);
  var edge=ConsistencyEval(ConsistencySnap(2,100,true,version:2,evidence:ConsistencyNow-PositionConsistency.ReportGrace),ConsistencySnap(1,100,true,version:12,evidence:ConsistencyNow),0.25,1);
  Eq(PositionConsistencyStatus.WaitingReports,edge.Status); Eq("wait",edge.Badge);
  var confirmed=ConsistencyEval(ConsistencySnap(2,100,true,version:2,evidence:ConsistencyNow.AddSeconds(-4)),ConsistencySnap(1,100,true,version:12,evidence:ConsistencyNow),0.25,1);
  Eq(PositionConsistencyStatus.QtyDiverge,confirmed.Status); Eq(-1,confirmed.QtyDelta); Eq(PositionConsistencyStatus.QtyMatch!=confirmed.Status,true);
  var future=ConsistencyEval(ConsistencySnap(2,100,true,version:1,evidence:ConsistencyNow.AddSeconds(2)),ConsistencySnap(0,0,false,version:9,evidence:ConsistencyNow),0.25,1);
  Eq(PositionConsistencyStatus.WaitingReports,future.Status); Eq("wait",future.Badge); NullDelta(future.QtyDelta);
  var flatInFlight=ConsistencyEval(ConsistencySnap(0,0,false,version:2,evidence:ConsistencyNow),ConsistencySnap(2,100,true,version:11,evidence:ConsistencyNow),0.25,1);
  Eq(PositionConsistencyStatus.WaitingReports,flatInFlight.Status); Eq("wait",flatInFlight.Badge); NullDelta(flatInFlight.QtyDelta);
  var stale=ConsistencyEval(ConsistencySnap(2,100,true,read:ConsistencyNow.AddSeconds(-4)),ConsistencySnap(2,100,true,read:ConsistencyNow.AddSeconds(-4)));
  Eq(PositionConsistencyStatus.Unavailable,stale.Status); Eq(PositionConsistency.ReasonStale,stale.Reason); Eq(PositionConsistency.Dash,stale.Badge); Eq(PositionConsistencyStatus.QtyMatch!=stale.Status,true);
  var never=ConsistencyEval(ConsistencySnap(2,100,true,read:DateTime.MinValue),ConsistencySnap(2,100,true));
  Eq(PositionConsistency.ReasonStale,never.Reason);
  var down=ConsistencyEval(ConsistencySnap(2,100,true,connected:false),ConsistencySnap(2,100,true));
  Eq(PositionConsistency.ReasonDisconnected,down.Reason); Eq(PositionConsistency.Dash,down.Badge); NullDelta(down.PriceDeltaTicks);
  var back=ConsistencyEval(ConsistencySnap(2,100,true,connected:true),ConsistencySnap(2,100.25,true,connected:true),0.25,1);
  Eq(PositionConsistencyStatus.QtyMatch,back.Status); Eq(1,back.PriceDeltaTicks);
  var followerDown=ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,100,true,connected:false));
  Eq(PositionConsistency.ReasonDisconnected,followerDown.Reason);
  var mark=new EvidenceMark();
  mark=PositionConsistency.Note(mark,2,true,100,ConsistencyNow);
  Eq(1L,mark.Version);
  var same=PositionConsistency.Note(mark,2,true,100,ConsistencyNow.AddSeconds(1));
  Eq(1L,same.Version); Eq(ConsistencyNow,same.EvidenceUtc);
  var moved=PositionConsistency.Note(same,2,true,100.25,ConsistencyNow.AddSeconds(2));
  Eq(2L,moved.Version); Eq(100.25,moved.Average);
  var fresh=DateTime.UtcNow;
  var live=PositionConsistency.Evaluate(ConsistencySnap(2,100,true,read:fresh,evidence:fresh),ConsistencySnap(2,100,true,read:fresh,evidence:fresh),0.25,1);
  Eq(PositionConsistencyStatus.QtyMatch,live.Status);
 }
 static void PositionConsistencyDisplayPrefs()
 {
  int n;
  Eq(true,DisplayPrefs.TryReadAvgWarnTicks("{\"avgWarnTicks\":2}",out n)); Eq(2,n);
  Eq(true,DisplayPrefs.TryReadAvgWarnTicks("\n{\n  \"avgWarnTicks\": 0 }\n",out n)); Eq(0,n);
  Eq(true,DisplayPrefs.TryReadAvgWarnTicks("\uFEFF{\"avgWarnTicks\":100}",out n)); Eq(100,n);
  Eq(false,DisplayPrefs.TryReadAvgWarnTicks("{\"avgWarnTicks\":-1}",out n));
  Eq(false,DisplayPrefs.TryReadAvgWarnTicks("{\"avgWarnTicks\":101}",out n));
  Eq(false,DisplayPrefs.TryReadAvgWarnTicks("{\"avgWarnTicks\":1.5}",out n));
  Eq(false,DisplayPrefs.TryReadAvgWarnTicks("{\"avgWarnTicks\":01}",out n));
  Eq(false,DisplayPrefs.TryReadAvgWarnTicks("{\"avgWarnTicks\":1,\"trade\":true}",out n));
  Eq(false,DisplayPrefs.TryReadAvgWarnTicks("",out n)); Eq(false,DisplayPrefs.TryReadAvgWarnTicks(null,out n));
  Eq(false,DisplayPrefs.TryParseTicks("-1",out n)); Eq(false,DisplayPrefs.TryParseTicks("1,000",out n)); Eq(true,DisplayPrefs.TryParseTicks("15",out n)); Eq(15,n);
  Eq("{\"avgWarnTicks\":1}",DisplayPrefs.ToJson(1));
  string path=System.IO.Path.Combine(System.IO.Path.GetTempPath(),"kinfx-display-prefs-"+Guid.NewGuid().ToString("N")+".json");
  DisplayPrefs.SaveAvgWarnTicks(path,7);
  Eq(true,DisplayPrefs.TryReadAvgWarnTicks(System.IO.File.ReadAllText(path),out n)); Eq(7,n);
  DisplayPrefs.SaveAvgWarnTicks(path,0); Eq(true,DisplayPrefs.TryReadAvgWarnTicks(System.IO.File.ReadAllText(path),out n)); Eq(0,n);
  System.IO.File.Delete(path);
  var xml=SettingsStore.ToXml(new[]{new SavedAccount{Name="Sim",Settings=new RiskSettings()}},"MNQ 12-26","UTC",0);
  Eq(false,xml.ToString().Contains("avgWarnTicks"));
  string was=Lang.Current;
  try
  {
   Lang.Set("zh");
   Eq(true,Lang.T(PositionConsistency.Disclaimer).Contains("不會自動交易"));
   Eq(true,Lang.T(PositionConsistency.ReasonPrice).Contains("成交均價"));
   Eq(true,Lang.T(PositionConsistency.ReasonQtyDiverge).Contains("數量偏離"));
   Eq(false,Lang.T(PositionConsistency.ReasonPrice)==PositionConsistency.ReasonPrice);
   var tip=PositionConsistency.FormatTip(ConsistencyEval(ConsistencySnap(2,100,true),ConsistencySnap(2,100.75,true),0.25,1));
   Eq(true,tip.Contains("不會自動交易")); Eq(true,tip.Contains("avg +3t adverse"));
   Eq(true,Lang.Show("Avg drift Sim: avg +3t adverse (display only — no order)","zh").Contains("不會下單"));
  }
  finally { Lang.Set(was); }
 }

 static void StandardDefaultsAndQuickApply() {
  var d=new CopyDefaults();var s=d.NewAccount();
  Eq("Ratio",s.SizingMode);Eq(1.0,s.Ratio);Eq(1,s.FixedQuantity);Eq("Floor",s.RoundingMode);
  Eq("Clamp",s.CapBehavior);Eq(10,s.MaxContracts);Eq(true,s.CopyAtm);Eq(true,s.AutoRefollow);Eq("LockNotify",s.OnDivergence);
  d.MirrorProtectiveOrders=false;d.FixedQuantity=4;d.SizingMode="Fixed";
  s.Alias="keep";s.HighWater=321;var applied=d.ApplyTo(s);
  Eq("keep",applied.Alias);Eq(321.0,applied.HighWater);Eq(false,applied.CopyAtm);Eq(true,s.CopyAtm);
  Eq(4,SizingPolicy.PlanEntry(100,applied).Quantity);
 }
 static void RatioFloorNearestCeilingAndDecimalPrecision() {
  var s=new RiskSettings{Ratio=0.29,MaxContracts=50};
  Eq(29,SizingPolicy.PlanEntry(100,s).Quantity);
  s.Ratio=0.5;Eq(1,SizingPolicy.PlanEntry(3,s).Quantity);
  Eq(true,SizingPolicy.PlanEntry(1,s).Reason.Length>0);
  s.RoundingMode="Nearest";Eq(2,SizingPolicy.PlanEntry(3,s).Quantity);
  s.Ratio=0.1;Eq(0,SizingPolicy.PlanEntry(3,s).Quantity);
  s.RoundingMode="Ceiling";Eq(1,SizingPolicy.PlanEntry(3,s).Quantity);
  s.RoundingMode="Bad";Eq(0,SizingPolicy.PlanEntry(3,s).Quantity);
 }
 static void ClampSkipAndPreviewRespectPendingExposure() {
  var s=new RiskSettings{Ratio=2,MaxContracts=8};
  var p=SizingPolicy.PlanEntry(3,s,3,2);Eq(3,p.Quantity);Eq(true,p.Reason.Contains("Clamped"));
  var summary=new[]{new StartSummaryRow{Name="A",Settings=s,OwnedAbs=3,PendingEntries=2}};
  Eq(true,DashboardChoices.StartSummary("L","MES",3,summary,false).Contains(p.Reason));
  s.CapBehavior="Skip";Eq(0,SizingPolicy.PlanEntry(3,s,3,2).Quantity);
  Eq(true,DashboardChoices.StartSummary("L","MES",3,summary,false).Contains("skipped"));
  Eq(6,SizingPolicy.PlanEntry(3,s,1,1).Quantity);
  Eq(0,SizingPolicy.PlanEntry(1,s,int.MaxValue,int.MaxValue).Quantity);
 }
 static void BaselineChangesOnlyOnExplicitEdit() {
  var draft=new RiskSettingsDraft(new RiskSettings{Baseline=7});
  draft.Set("Alias","A");draft.Set("Ratio","0.25");Eq(false,draft.Build(false).BaselineSet);
  draft.Set("Baseline","0");Eq(true,draft.Build(false).BaselineSet);
 }
 static void BulkPatchPreservesIdentityHistoryAndLatch() {
  var row=new SavedAccount{Name="A",Settings=new RiskSettings{Alias="first",BaselineSet=true,Baseline=-4,HighWater=22,Loss=111},Latch=new RiskLatch{Locked=true}};
  var source=new RiskSettings{Alias="second",Ratio=0.5,Target=222,Loss=333,FlatOnLimit=true};
  var patched=BulkEdit.Patch(row.Settings,source,new[]{"Ratio","Target"});
  Eq("first",patched.Alias);Eq(-4.0,patched.Baseline);Eq(true,patched.BaselineSet);Eq(22.0,patched.HighWater);
  Eq(0.5,patched.Ratio);Eq(222.0,patched.Target);Eq(111.0,patched.Loss);Eq(false,patched.FlatOnLimit);Eq(true,row.Latch.Locked);
  foreach(string key in new[]{"Alias","Baseline","HighWater","BaselineSet","BestDay","TotalProfit"}){
   bool rejected=false;try{BulkEdit.Patch(row.Settings,source,new[]{key});}catch(ArgumentException){rejected=true;}Eq(true,rejected);
  }
 }
 static void V2MigrationPreservesLegacyBehaviorAndBackup() {
  var xml=System.Xml.Linq.XElement.Parse("<KINFX version='2' instrument='MES' zone='UTC' resetHour='0'><Account name='A' MaxContracts='1' Ratio='0.5' Alias='alias' Group='one' Preset='legacy' CopyAtm='false' FlatOnLimit='true' Baseline='-17.25' BaselineSet='true' HighWater='8' locked='true' reason='Daily loss' OnDivergence='FlattenOnce'/><Account name='B' AutoRefollow='true'/></KINFX>");
  var rows=SettingsStore.FromXml(xml);var a=rows[0];var s=a.Settings;
  Eq(1,s.MaxContracts);Eq("Skip",s.CapBehavior);Eq("Ratio",s.SizingMode);Eq("Floor",s.RoundingMode);Eq("LockNotify",s.OnDivergence);
  Eq(0,SizingPolicy.PlanEntry(4,s).Quantity);Eq(false,s.AutoRefollow);Eq(true,rows[1].Settings.AutoRefollow);
  Eq(false,s.CopyAtm);Eq(true,s.FlatOnLimit);Eq("alias",s.Alias);Eq("one",s.Group);Eq("legacy",s.Preset);
  Eq(true,s.BaselineSet);Eq(-17.25,s.Baseline);Eq(8.0,s.HighWater);Eq(true,a.Latch.Locked);Eq("Daily loss",a.Latch.Reason);
  string path=System.IO.Path.GetFullPath("v2-migration.xml");xml.Save(path);
  var before=System.IO.File.ReadAllBytes(path);
  var migrated=SettingsStore.ToXml(rows,"MES","UTC",0);
  SettingsStore.AtomicSave(path,migrated);SettingsStore.AtomicSave(path,migrated);
  Eq(true,before.SequenceEqual(System.IO.File.ReadAllBytes(path+".v2.bak")));
  var back=SettingsStore.FromXml(System.Xml.Linq.XElement.Load(path))[0];
  Eq(true,back.Latch.Locked);Eq("Skip",back.Settings.CapBehavior);Eq(false,back.Settings.AutoRefollow);
 }
 static void V3RoundTripAndFailClosedSchemas() {
  var d=new CopyDefaults{Ratio=0.29,FixedQuantity=3,SizingMode="Fixed",RoundingMode="Nearest"};
  var x=SettingsStore.ToXml(new[]{new SavedAccount{Name="A",Settings=d.NewAccount()}},"MES","UTC",1,d);
  Eq(3,(int)x.Attribute("version"));Eq("UTC",(string)x.Element("Session").Attribute("zone"));
  foreach(string key in new[]{"Copy","Risk","State"})Eq(true,x.Element("Account").Element(key)!=null);
  Eq("Fixed",SettingsStore.ReadDefaults(x).SizingMode);Eq(3,SettingsStore.FromXml(x)[0].Settings.FixedQuantity);
  var bad=new System.Xml.Linq.XElement(x);bad.Add(new System.Xml.Linq.XElement(bad.Element("Account")));
  bool rejected=false;try{SettingsStore.FromXml(bad);}catch(System.IO.InvalidDataException){rejected=true;}Eq(true,rejected);
  var file=System.IO.Path.GetFullPath("future.xml");System.IO.File.WriteAllText(file,"<KINFX version='4'/>");
  rejected=false;try{SettingsStore.AtomicSave(file,x);}catch(System.IO.InvalidDataException){rejected=true;}
  Eq(true,rejected);Eq("<KINFX version='4'/>",System.IO.File.ReadAllText(file));
 }
 static void CommitAndPersistenceFailuresVetoStart() {
  int writes=0;string error;
  Eq(false,SettingsStore.TryCommitAndPersist(()=>false,()=>writes++,out error));Eq(0,writes);Eq(true,error.Length>0);
  Eq(false,SettingsStore.TryCommitAndPersist(()=>true,()=>{throw new System.IO.IOException();},out error));Eq(true,error.Length>0);
  Eq(true,SettingsStore.TryCommitAndPersist(()=>true,()=>writes++,out error));Eq("",error);Eq(1,writes);
 }
 static void StructuredAlertsCooldownAndEmailPrivacy() {
  var d=NotifyPrefs.Defaults();Eq(false,d.EmailEnabled);Eq(false,d.SoundEnabled);
  d.To="trader+desk@example.org";d.EmailEnabled=true;d.SoundEnabled=true;d.CooldownMinutes=2;
  d.On.Add(NotifyPrefs.FlattenUnknown);d.On.Add(NotifyPrefs.Divergence);
  var saved=NotifyPrefs.Parse(NotifyPrefs.Serialize(d));Eq(true,saved.Enabled);Eq(true,saved.SoundEnabled);Eq(2,saved.CooldownMinutes);
  var line=LogClassifier.Classify(new CopierEvent{EventCode=NotifyPrefs.FlattenUnknown,AccountKey="acct",Severity="Error",Message="changed wording "+d.To});
  Eq(NotifyPrefs.FlattenUnknown,NotifyPrefs.KindOf(line));var limiter=new NotifyPrefs.Limiter();var now=DateTime.UtcNow;
  Eq(false,NotifyPrefs.Decide(saved,limiter,line,null,now).Body.Contains("@"));
  Eq(null,NotifyPrefs.Decide(saved,limiter,line,null,now.AddMinutes(1)));
  Eq(true,NotifyPrefs.Decide(saved,limiter,line,null,now.AddMinutes(2))!=null);
  Eq(false,LogExport.Mask("one@host.net and two@test.io",new string[0]).Contains("@"));
  Eq("resume",ConfirmPrefs.KindFor("resume"));Eq(false,ConfirmPrefs.MustAsk("resume",ConfirmPrefs.Parse(new[]{"skip=resume"})));
 }
}
