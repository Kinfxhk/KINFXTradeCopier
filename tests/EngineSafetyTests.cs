using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using NinjaTrader.NinjaScript.AddOns.Kinfx;
namespace NinjaTrader.Core {public static class Globals {public static DateTime MaxDate=DateTime.MaxValue;}}
namespace NinjaTrader.Cbi {
 public enum Provider {Simulator,Playback,Live} public enum ConnectionStatus {Connected,Disconnected} public class Connection {public ConnectionStatus Status=ConnectionStatus.Connected;}
 public enum Currency {Usd} public enum MarketPosition {Long,Short,Flat} public enum OrderAction {Buy,Sell,SellShort,BuyToCover} public enum OrderType {Market,Limit,StopMarket,StopLimit,MIT,Unsupported} public enum OrderEntry {Manual} public enum TimeInForce {Day,Gtd}
 public enum OrderState {Submitted,Accepted,Working,TriggerPending,Cancelled,Rejected,Filled,PartFilled,Initialized,ChangePending,ChangeSubmitted} public enum AccountItem {RealizedProfitLoss,UnrealizedProfitLoss,NetLiquidation,SodLiquidatingValue}
 public class Instrument {public string FullName="MES 12-26";} public class Position {public Instrument Instrument;public int Quantity;public MarketPosition MarketPosition;}
 public class Order {public Account Account;public Instrument Instrument;public string Name,Oco,OrderId;public OrderAction OrderAction;public OrderType OrderType;public OrderEntry OrderEntry;public TimeInForce TimeInForce;public DateTime Gtd;public OrderState OrderState;public int Quantity,Filled,QuantityChanged;public double LimitPrice,StopPrice,LimitPriceChanged,StopPriceChanged;public static bool IsTerminalState(OrderState s){return s==OrderState.Filled||s==OrderState.Rejected||s==OrderState.Cancelled;}}
 public class OrderEventArgs:EventArgs {public Order Order;public OrderState OrderState;public int Quantity,Filled;public string OrderId;public double LimitPrice,StopPrice;}
 // Deliberately fake sink: only counters and in-memory synthetic collections. No NT assembly or brokerage access.
 public class Account {
  public string Name;public Provider Provider=Provider.Simulator;public Connection Connection=new Connection();public Currency Denomination=Currency.Usd;
  public List<Position> Positions=new List<Position>();
  readonly List<Order> orders=new List<Order>();public Action OrdersReadHook;
  public List<Order> Orders {get{var hook=OrdersReadHook;if(hook!=null)hook();return orders;}}
  public event EventHandler<OrderEventArgs> OrderUpdate;
  public double Pnl,Equity=50000;public int Submits,Changes,Cancels,Flattens,Creates,CancelAttempts;
  public ManualResetEvent FlattenEntered,FlattenRelease;public bool ThrowSubmit,ThrowCancel,ThrowFlatten;public ManualResetEvent CreateEntered,CreateRelease,SubmitEntered,SubmitRelease,CancelEntered,CancelRelease;public bool AsyncCancel,NoopFlatten,FlattenWorkingBeforeThrow;
  public double Get(AccountItem i,Currency c){return i==AccountItem.RealizedProfitLoss?Pnl:i==AccountItem.UnrealizedProfitLoss?0:Equity;}
  // RealCreate mimics real NinjaTrader 8.1.8.3: CreateOrder fires an Initialized OrderUpdate carrying a client GUID, and Submit replaces it by an exchange id.
  public bool RealCreate;int exchangeIds;
  public Order CreateOrder(Instrument i,OrderAction a,OrderType t,OrderEntry e,TimeInForce tif,int q,double l,double s,string oco,string n,DateTime g,object ignored){Interlocked.Increment(ref Creates);if(CreateEntered!=null){CreateEntered.Set();CreateRelease.WaitOne();}var o=new Order {Account=this,Instrument=i,OrderAction=a,OrderType=t,OrderEntry=e,TimeInForce=tif,Quantity=q,LimitPrice=l,StopPrice=s,Oco=oco,Name=n,Gtd=g};if(RealCreate){o.OrderId=Guid.NewGuid().ToString("N");o.OrderState=OrderState.Initialized;lock(orders)orders.Add(o);Emit(o);}return o;}
  public int SubmitAttempts;public ManualResetEvent ChangeEntered,ChangeRelease;public void Submit(Order[] orders){Interlocked.Increment(ref SubmitAttempts);if(SubmitEntered!=null){SubmitEntered.Set();SubmitRelease.WaitOne();}if(ThrowSubmit)throw new InvalidOperationException("Synthetic submit error");foreach(var o in orders){lock(Orders)if(!Orders.Contains(o))Orders.Add(o);if(RealCreate)o.OrderId="69900"+Interlocked.Increment(ref exchangeIds);o.OrderState=OrderState.Working;Interlocked.Increment(ref Submits);Emit(o);}}
  // Synthetic unknown acceptance: mutate the provider wrapper, but withhold its callback or throw AFTER applying.
  public bool SuppressChangeAck,ThrowChangeAfterApply;public int IgnoreChangeQuantity=-1;public Action<Order> ChangeHook;
  public System.Collections.Generic.List<int> ChangeQuantities=new System.Collections.Generic.List<int>();public System.Collections.Generic.List<int> ChangePrices=new System.Collections.Generic.List<int>();
  public void Change(Order[] orders){if(ChangeEntered!=null){ChangeEntered.Set();ChangeRelease.WaitOne();}foreach(var o in orders){var hook=ChangeHook;if(hook!=null)hook(o);Thread.Sleep(1);lock(ChangePrices)ChangePrices.Add((int)o.LimitPriceChanged);lock(ChangeQuantities)ChangeQuantities.Add(o.QuantityChanged);if(o.QuantityChanged!=IgnoreChangeQuantity){o.Quantity=o.QuantityChanged;o.LimitPrice=o.LimitPriceChanged;o.StopPrice=o.StopPriceChanged;}Interlocked.Increment(ref Changes);if(ThrowChangeAfterApply)throw new InvalidOperationException("Synthetic change accepted then threw");if(!SuppressChangeAck)Emit(o);}}
  // Deliver immutable quantities independently of the mutable wrapper, like a delayed provider callback.
  public void EmitCaptured(Order o,int quantity,int filled,OrderState state){var h=OrderUpdate;if(h!=null)h(this,new OrderEventArgs{Order=o,OrderId=o.OrderId,Quantity=quantity,Filled=filled,OrderState=state,LimitPrice=o.LimitPrice,StopPrice=o.StopPrice});}

  public void Cancel(Order[] orders){Interlocked.Increment(ref CancelAttempts);if(CancelEntered!=null){CancelEntered.Set();CancelRelease.WaitOne();}if(AsyncCancel){Interlocked.Add(ref Cancels,orders.Length);return;}if(ThrowCancel)throw new InvalidOperationException("Synthetic cancel error");foreach(var o in orders){o.OrderState=OrderState.Cancelled;Interlocked.Increment(ref Cancels);Emit(o);}}
  // Real NinjaTrader Flatten cancels WORKING orders only; it never rewrites an already Filled order to Cancelled.
  static bool OrderStateIsTerminal(OrderState s){return s==OrderState.Filled||s==OrderState.Cancelled||s==OrderState.Rejected;}
  public void Flatten(Instrument[] inst){if(FlattenEntered!=null){FlattenEntered.Set();FlattenRelease.WaitOne();}if(NoopFlatten){Interlocked.Increment(ref Flattens);return;}if(ThrowFlatten){if(FlattenWorkingBeforeThrow){var pending=CreateOrder(inst[0],OrderAction.Sell,OrderType.Market,OrderEntry.Manual,TimeInForce.Day,2,0,0,"","SyntheticPendingFlatten",DateTime.MaxValue,null);pending.OrderState=OrderState.Working;Orders.Add(pending);Emit(pending);}throw new InvalidOperationException("Synthetic flatten error");}Interlocked.Increment(ref Flattens);foreach(var o in Orders.ToArray().Where(x=>!OrderStateIsTerminal(x.OrderState)))Cancel(new[]{o});lock(Positions)Positions.Clear();var fake=CreateOrder(inst[0],OrderAction.Sell,OrderType.Market,OrderEntry.Manual,TimeInForce.Day,1,0,0,"","SyntheticFlatten",DateTime.MaxValue,null);fake.OrderState=OrderState.Submitted;Emit(fake);}
  public void Emit(Order o){var h=OrderUpdate;if(h!=null)h(this,new OrderEventArgs {Order=o,OrderId=o.OrderId,OrderState=o.OrderState,Quantity=o.Quantity,Filled=o.Filled,LimitPrice=o.LimitPrice,StopPrice=o.StopPrice});}
 }
}
class EngineSafetyTests {
 static int Main(string[] args){var names=args.Length==0?new[]{"StopLedgerSafety"}:args[0].Split(',');int pass=0,fail=0;foreach(var name in names)try{typeof(EngineSafetyTests).GetMethod(name,System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic).Invoke(null,null);Console.WriteLine("PASS "+name);pass++;}catch(Exception ex){Console.WriteLine("FAIL "+name+" "+(ex.InnerException??ex));fail++;}Console.WriteLine("TOTAL pass="+pass+" fail="+fail);return fail==0?0:1;}
 static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
 static void Wait(Func<bool> condition,string message){for(int i=0;i<300;i++){if(condition())return;Thread.Sleep(10);}throw new Exception("timeout: "+message);}
 static NinjaTrader.Cbi.Instrument inst=new NinjaTrader.Cbi.Instrument();
 static NinjaTrader.Cbi.Order LeaderOrder(NinjaTrader.Cbi.Account a,NinjaTrader.Cbi.OrderAction action,string oco="",int qty=2){var o=a.CreateOrder(inst,action,NinjaTrader.Cbi.OrderType.Limit,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,qty,100,0,oco,"SyntheticLeader",DateTime.MaxValue,null);o.OrderState=NinjaTrader.Cbi.OrderState.Submitted;return o;}
 static void ManualWorkingOrderWithoutCallbackLocks(){
  var l=new NinjaTrader.Cbi.Account{Name="Manual poll lead"};var a=new NinjaTrader.Cbi.Account{Name="Manual poll follow"};int locks=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locks))){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"manual poll arm");lock(a.Orders)a.Orders.Add(LeaderOrder(a,NinjaTrader.Cbi.OrderAction.Buy));l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>locks==1,"unknown manual working collection activity locks without callback");Check(a.Submits==0&&a.Cancels==0,"unknown working activity never adopted or cancelled");
  }
 }
 static void CancelledExitCancelsEntry(){
  var l=new NinjaTrader.Cbi.Account{Name="Cancelled exit lead"};var a=new NinjaTrader.Cbi.Account{Name="Cancelled exit follow"};int locks=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locks))){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"cancelled exit arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"cancelled exit entry");a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(a.Orders[0]);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"cancelled protection",4));Wait(()=>a.Submits==2,"cancelled protection");a.Orders[1].OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(a.Orders[1]);Wait(()=>a.Cancels==1,"terminal cancelled protection cancels entry remainder");Wait(()=>locks==1,"lost protection surfaces durable lock");
  }
 }
 static void DetachedDelegateCannotEnterRestart(){
  var l=new NinjaTrader.Cbi.Account{Name="Detached delegate lead"};var a=new NinjaTrader.Cbi.Account{Name="Detached delegate follow"};
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   var fs=new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())};e.Start(l,inst,fs);Wait(()=>e.EntriesArmed,"delegate initial arm");var stale=(EventHandler<NinjaTrader.Cbi.OrderEventArgs>)typeof(NinjaTrader.Cbi.Account).GetField("OrderUpdate",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(l);
   e.StopFlat();Wait(()=>!e.Attached,"delegate detach");e.Start(l,inst,fs);Wait(()=>e.EntriesArmed,"delegate restart arm");var order=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);stale(l,new NinjaTrader.Cbi.OrderEventArgs{Order=order,OrderId=order.OrderId,Filled=order.Filled,OrderState=order.OrderState,Quantity=order.Quantity,LimitPrice=order.LimitPrice});Thread.Sleep(100);Check(a.Submits==0,"detached session delegate cannot enter restarted same leader session");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"current delegate copies");
  }
 }
 static void DuplicateFollowersRejected(){
  var l=new NinjaTrader.Cbi.Account{Name="Duplicate lead"};var a=new NinjaTrader.Cbi.Account{Name="Duplicate follow"};
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   var f=Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch());e.Start(l,inst,new[]{f,f});Thread.Sleep(100);Check(!e.Attached&&!e.EntriesArmed,"duplicate follower selections cannot arm / double copy");
  }
 }
 static void CompletedExitRetiresDelayedBracket(){
  var l=new NinjaTrader.Cbi.Account{Name="Retired bracket lead"};var a=new NinjaTrader.Cbi.Account{Name="Retired bracket follow"};
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"retired bracket arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"retired entry");a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(a.Orders[0]);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"first close",2));Wait(()=>a.Submits==2,"first close");var waiting=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"independent waiting bracket",4);l.Emit(waiting);Thread.Sleep(100);Check(a.Submits==2,"independent close waits reserved budget");a.Orders[1].Filled=2;a.Orders[1].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Emit(a.Orders[1]);Wait(()=>a.Cancels==1,"retire remainder");
   // Explicit leader cancellation invalidates deferred intent even when its claimed lots arrive later.
   waiting.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(waiting);Thread.Sleep(100);
   a.Orders[0].Filled=4;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(a.Orders[0]);e.Poll();Thread.Sleep(100);Check(a.Submits==2,"leader-cancelled waiting intent never resumes on late fill");
  }
 }
 static void SettingsFrozenAtRequest(){
  var l=new NinjaTrader.Cbi.Account{Name="Frozen request lead"};var a=new NinjaTrader.Cbi.Account{Name="Frozen request follow"};var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);int calls=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{if(Interlocked.Increment(ref calls)==1){entered.Set();release.WaitOne();}},(n,r)=>{})){
   e.GuardedPause();Check(entered.WaitOne(3000),"frozen settings worker barrier");var settings=new RiskSettings{MaxContracts=10,Ratio=1};e.Start(l,inst,new[]{Tuple.Create(a,settings,new RiskLatch())});settings.Ratio=4;release.Set();Wait(()=>e.EntriesArmed,"frozen settings arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"frozen settings copy");Check(a.Orders[0].Quantity==2,"settings captured before Start enters worker queue");
  }
 }
 static void ExitCannotAdoptManualExposure(){
  var l=new NinjaTrader.Cbi.Account{Name="Adoption lead"};var a=new NinjaTrader.Cbi.Account{Name="Adoption follow"};int locks=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locks))){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"adoption arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"adoption owned entry");a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=8,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(a.Orders[0]);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"adoption bracket",8));Wait(()=>a.Submits==2,"owned subset exit");Check(a.Orders[1].Quantity==2,"exit only covers owned subset, never adopts unrelated exposure");Check(locks==1,"unknown excess position locks");
  }
 }
 static void ReFollowRequiresExecutionFlat(){
  var l=new NinjaTrader.Cbi.Account{Name="ReFollow ledger lead"};var a=new NinjaTrader.Cbi.Account{Name="ReFollow ledger follow"};AccountTelemetry latest=null;
  using(var e=new CopierEngine(s=>{},t=>{latest=t;},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"refollow ledger arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"refollow ledger entry");a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(a.Orders[0]);Follow(e,a.Name,false);Wait(()=>latest!=null&&!latest.Following,"refollow off");Follow(e,a.Name,true);Thread.Sleep(100);Check(!latest.Following,"refollow blocked by owned fill even before Position collection catches up");
  }
 }
 static void RiskDuringChange(){
  var l=new NinjaTrader.Cbi.Account{Name="Change risk lead"};var a=new NinjaTrader.Cbi.Account{Name="Change risk follow"};
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"change risk arm");var order=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(order);Wait(()=>a.Submits==1,"change risk entry");a.Pnl=100;order.Quantity=1;order.LimitPrice=99;order.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(order);Wait(()=>a.Cancels==1,"change risk cancel");Thread.Sleep(100);Check(a.Changes==0,"risk cancellation must not be followed by Change on terminal entry");
  }
 }
 static void OffDuringCreate(){
  var l=new NinjaTrader.Cbi.Account{Name="Create barrier lead"};var a=new NinjaTrader.Cbi.Account{Name="Create barrier follow",CreateEntered=new ManualResetEvent(false),CreateRelease=new ManualResetEvent(false)};AccountTelemetry latest=null;
  using(var e=new CopierEngine(s=>{},t=>{latest=t;},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"create barrier arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Check(a.CreateEntered.WaitOne(3000),"create broker barrier");Follow(e,a.Name,false);a.CreateRelease.Set();Wait(()=>latest!=null&&!latest.Following,"create off drained");Check(a.Submits==0,"off while CreateOrder blocked prevents subsequent Submit");
  }
 }
 static void ReservationSurvivesMissingOrderCollection(){
  var l=new NinjaTrader.Cbi.Account{Name="Reservation lead"};var a=new NinjaTrader.Cbi.Account{Name="Reservation follow"};
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{CapBehavior="Skip",MaxContracts=3},new RiskLatch())});Wait(()=>e.EntriesArmed,"reservation arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"reservation entry");lock(a.Orders)a.Orders.Clear();l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Thread.Sleep(100);Check(a.Submits==1,"owned reservation retained when adapter Orders omits submitted order");
  }
 }
 static void OffRetainsExits(){
  var l=new NinjaTrader.Cbi.Account{Name="Off exits lead"};var a=new NinjaTrader.Cbi.Account{Name="Off exits follow"};AccountTelemetry latest=null;
  using(var e=new CopierEngine(s=>{},t=>{latest=t;},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"off exits arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"off exits entry");a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(a.Orders[0]);var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"off bracket",4);l.Emit(stop);Wait(()=>a.Submits==2,"off exits stop");Follow(e,a.Name,false);Wait(()=>a.Cancels==1&&latest!=null&&!latest.Following,"off exits telemetry");Check(a.Orders[1].OrderState==NinjaTrader.Cbi.OrderState.Working,"off preserves protective exit");Check(latest.State!="Active","disabled telemetry must never claim active");Check(latest.Position==2&&latest.Direction=="Long","off telemetry current direction / position");
   Follow(e,a.Name,true);Thread.Sleep(100);Check(!latest.Following,"follow blocked while exposure or exits remain");stop.LimitPrice=99;l.Emit(stop);Wait(()=>a.Changes==1,"disabled follower still manages exit changes");
  }
 }
 static void OppositePendingEntries(){
  var l=new NinjaTrader.Cbi.Account{Name="Opposite lead"};var a=new NinjaTrader.Cbi.Account{Name="Opposite follow"};int locks=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locks))){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"opposite arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"opposite buy");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.SellShort));Wait(()=>locks==1,"opposite pending side rejected");Check(a.Submits==1,"never submit pending opposite-direction entry");
  }
 }
 static void ManualActivityLocks(){
  var l=new NinjaTrader.Cbi.Account{Name="Manual lead"};var a=new NinjaTrader.Cbi.Account{Name="Manual follow"};int locks=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locks))){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"manual arm");var manual=LeaderOrder(a,NinjaTrader.Cbi.OrderAction.Buy);a.Orders.Add(manual);a.Emit(manual);Wait(()=>locks==1,"unknown follower activity must fail closed");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Thread.Sleep(100);Check(a.Submits==0&&a.Cancels==0,"manual activity neither adopted nor cancelled");
  }
 }
 static void FlatWorkingExits(){
  var l=new NinjaTrader.Cbi.Account{Name="Flat exits lead"};var a=new NinjaTrader.Cbi.Account{Name="Flat exits follow"};int locks=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locks))){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"flat exit arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"flat exit entry");a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(a.Orders[0]);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"flat exits bracket"));Wait(()=>a.Submits==2,"flat exit protection");a.Positions.Clear();e.Poll();Drain(e);Check(a.Orders[1].OrderState==NinjaTrader.Cbi.OrderState.Working,"ambiguous flat must not cancel only protection");Wait(()=>locks==1,"flat position / execution mismatch locks");
  }
 }
 static void InvalidLeaderLocks(){
  foreach(string bad in new[]{"action","type","nan","oversize"}){
   var l=new NinjaTrader.Cbi.Account{Name="Invalid lead "+bad};var a=new NinjaTrader.Cbi.Account{Name="Invalid follow "+bad};int locks=0;
   using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locks))){
    e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"invalid arm");var order=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);if(bad=="action")order.OrderAction=(NinjaTrader.Cbi.OrderAction)999;if(bad=="type")order.OrderType=NinjaTrader.Cbi.OrderType.Unsupported;if(bad=="nan")order.LimitPrice=double.NaN;if(bad=="oversize")order.Quantity=int.MaxValue;l.Emit(order);Wait(()=>locks==1,"invalid leader durable lock "+bad);Check(a.Submits==0,"invalid leader no submit "+bad);
   }
  }
 }
 static void CancelFailureTelemetry(){
  var l=new NinjaTrader.Cbi.Account{Name="Cancel failure lead"};var a=new NinjaTrader.Cbi.Account{Name="Cancel failure follow",ThrowCancel=true};AccountTelemetry latest=null;int locks=0;
  using(var e=new CopierEngine(s=>{},t=>{latest=t;},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locks))){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"cancel failure arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"cancel failure entry");
   var m=typeof(CopierEngine).GetMethod("SetFollowing");Check(m.ReturnType==typeof(int),"SetFollowing must return request generation");int request=(int)m.Invoke(e,new object[]{a.Name,false});
   Wait(()=>latest!=null&&latest.DisablePending&&!latest.Following&&latest.Locked,"cancel failure locked off telemetry");var field=typeof(AccountTelemetry).GetField("FollowGeneration");Check(field!=null,"telemetry FollowGeneration required");Check((int)field.GetValue(latest)==request,"telemetry snapshots request generation");Check(locks==1,"cancel failure durable lock once");
   Follow(e,a.Name,true);Thread.Sleep(100);Check(!latest.Following,"unresolved cancellation cannot rearm");
  }
 }
 static void ExitCompletionCancelsEntry(){
  var l=new NinjaTrader.Cbi.Account{Name="Exit completion lead"};var a=new NinjaTrader.Cbi.Account{Name="Exit completion follow"};int locked=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locked))){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"completion arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"completion entry");var entry=a.Orders[0];entry.Filled=2;entry.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"completed bracket",4));Wait(()=>a.Submits==2,"completion stop");var stop=a.Orders[1];stop.Filled=2;stop.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Emit(stop);Wait(()=>a.Cancels==1,"exit completion cancels owned entry remainder");
   // Cancellation raced an in-flight fill: cumulative fills still increase monotonically.
   entry.Filled=4;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);Wait(()=>locked==1,"late uncovered fill must lock");e.Poll();Thread.Sleep(100);Check(a.Submits==2,"never resurrect stale completed bracket or replace entry");
  }
 }
 // ---- Competitor-issue replay (Austin's Trade Copier #3): the follower's copy of a protective STOP is REJECTED by the exchange
 // (price-limit error) after the leader's own stop already filled. Required: no silent open exposure, no resubmission / market fallback
 // (competitors resubmit as Market; this copier must not), the account locks, and the warning counts the unprotected lots.
 static void RejectedProtectiveStopLocksAndNeverResubmits(){
  var l=new NinjaTrader.Cbi.Account{Name="Rejected stop lead"};var a=new NinjaTrader.Cbi.Account{Name="Rejected stop follow"};int locked=0;string reason="";
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{Interlocked.Increment(ref locked);reason=r;})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"rejected-stop arm");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry copied");
   a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(a.Orders[0]);Drain(e);
   // leader places its protective stop; the follower copy is submitted ...
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"bracket",2);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=95;l.Emit(stop);
   Wait(()=>a.Submits==2,"follower protective stop submitted");
   // ... and the exchange rejects it (position stays open, nothing is protecting it)
   var rejected=a.Orders[1];rejected.OrderState=NinjaTrader.Cbi.OrderState.Rejected;a.Emit(rejected);Drain(e);
   Wait(()=>locked>=1,"rejected protective stop must lock the account");
   Thread.Sleep(150);Drain(e);
   Check(a.Submits==2,"no automatic resubmission and no market-order fallback after a rejected protective stop");
   Check(a.Flattens==0,"the copier never flattens on its own after a rejection");
   Check(reason.Length>0,"a lock reason is recorded");
  }
 }
 static void FailedFlattenKeepsProtection(){
  var l=new NinjaTrader.Cbi.Account{Name="Failed flatten lead"};var a=new NinjaTrader.Cbi.Account{Name="Failed flatten follow",ThrowFlatten=true};int locked=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locked))){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"failed flatten arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"failed flatten entry");a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(a.Orders[0]);
   // A throw cannot prove provider rejection. Preserve existing protection, block another close until explicit reconciliation.
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"existing protection"));Wait(()=>a.Submits==2,"pre-existing protection");Drain(e);var protection=a.Orders[1];
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>locked==1,"failed flatten lock");Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"post failure duplicate close"));Drain(e);Check(a.Submits==2,"ambiguous thrown Flatten cannot authorize duplicate reductions");Check(protection.OrderState==NinjaTrader.Cbi.OrderState.Working&&a.Cancels==0,"ambiguous Flatten preserves existing protection");Check(((Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e)).Values.SelectMany(x=>x).First().Follower.Flattening,"throw retains uncertain close acceptance");Check(!e.EntriesArmed,"failed flatten stays guarded");
  }
 }
 static void PerFollowerAtm(){
  var l=new NinjaTrader.Cbi.Account{Name="Per ATM lead"};var a=new NinjaTrader.Cbi.Account{Name="Per ATM off"};var b=new NinjaTrader.Cbi.Account{Name="Per ATM on"};var settings=new RiskSettings{MaxContracts=10,CopyAtm=false};
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,settings,new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10,CopyAtm=true},new RiskLatch())});Wait(()=>e.EntriesArmed,"per ATM arm");settings.CopyAtm=true;l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1&&b.Submits==1,"per ATM entry");
   foreach(var f in new[]{a,b}){f.Orders[0].Filled=2;f.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;f.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});f.Emit(f.Orders[0]);}
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"bracket"));Wait(()=>b.Submits==2,"ATM on bracket");Thread.Sleep(100);Check(a.Submits==1,"ATM off account skips bracket with frozen settings");var close=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell);close.OrderType=NinjaTrader.Cbi.OrderType.Market;l.Emit(close);Wait(()=>a.Submits==2,"ATM off market close");
  }
 }
 static void OldSessionCallbacks(){
  var old=new NinjaTrader.Cbi.Account{Name="Old lead"};var current=new NinjaTrader.Cbi.Account{Name="New lead"};var a=new NinjaTrader.Cbi.Account{Name="Session follower"};var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);int block=0;
  using(var e=new CopierEngine(s=>{},t=>{if(Interlocked.Exchange(ref block,0)==1){entered.Set();release.WaitOne();}},(attached,s)=>{},(n,r)=>{})){
   var fs=new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())};e.Start(old,inst,fs);Wait(()=>e.EntriesArmed,"old arm");Interlocked.Exchange(ref block,1);e.Poll();Check(entered.WaitOne(3000),"old callback worker barrier");
   e.StopFlat();e.Start(current,inst,fs);old.Emit(LeaderOrder(old,NinjaTrader.Cbi.OrderAction.Buy));release.Set();Wait(()=>e.EntriesArmed,"new arm");Thread.Sleep(100);Check(a.Submits==0,"old leader queued callback cannot leak into new session");current.Emit(LeaderOrder(current,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"new leader copies");
  }
 }
 static void ZeroQuantityUpdate(){
  var l=new NinjaTrader.Cbi.Account{Name="Zero leader"};var a=new NinjaTrader.Cbi.Account{Name="Zero follower"};
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Ratio=.25},new RiskLatch())});Wait(()=>e.EntriesArmed,"zero arm");var order=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4);l.Emit(order);Wait(()=>a.Submits==1,"zero initial");order.Quantity=1;order.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;order.Filled=1;l.Emit(order);Wait(()=>a.Cancels==1,"PartFilled zero desired cancels existing remainder");
  }
 }
 static void RiskCancelsOwned(){
  foreach(bool loss in new[]{false,true}){
   var l=new NinjaTrader.Cbi.Account{Name="Risk lead "+loss};var a=new NinjaTrader.Cbi.Account{Name="Risk follow "+loss};int locked=0;
   using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locked))){
    e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=loss?0:100,Loss=loss?100:0},new RiskLatch())});Wait(()=>e.EntriesArmed,"risk cancel arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"risk owned entry");
    var manual=LeaderOrder(a,NinjaTrader.Cbi.OrderAction.Buy);a.Orders.Add(manual);a.Pnl=loss?-100:100;e.Poll();Wait(()=>locked==1,"risk lock");Wait(()=>a.Cancels==1,"risk cancels owned entry remainder");Check(manual.OrderState==NinjaTrader.Cbi.OrderState.Submitted,"risk leaves manual order untouched");
    l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Thread.Sleep(100);Check(a.Submits==1,"risk blocks new entries");
   }
  }
 }
 static void ExecutionCap(){
  var l=new NinjaTrader.Cbi.Account{Name="Cap leader"};var a=new NinjaTrader.Cbi.Account{Name="Cap follower"};
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{CapBehavior="Skip",MaxContracts=3},new RiskLatch())});Wait(()=>e.EntriesArmed,"cap arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"cap entry");a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(a.Orders[0]);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Thread.Sleep(150);Check(a.Submits==1,"filled exposure missing from Position must still consume cap");
  }
 }
 static void Follow(CopierEngine e,string name,bool on){var m=typeof(CopierEngine).GetMethod("SetFollowing");Check(m!=null,"SetFollowing API missing");m.Invoke(e,new object[]{name,on});}
 static void FollowingSafety(){
  var l=new NinjaTrader.Cbi.Account{Name="Follow leader"};var a=new NinjaTrader.Cbi.Account{Name="Follow A"};var b=new NinjaTrader.Cbi.Account{Name="Follow B"};var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);int block=0;
  using(var e=new CopierEngine(s=>{},t=>{if(t.Name==a.Name&&Interlocked.Exchange(ref block,0)==1){entered.Set();release.WaitOne();}},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"follow arm");
   var first=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(first);Wait(()=>a.Submits==1&&b.Submits==1,"follow first");
   Interlocked.Exchange(ref block,1);e.Poll();Check(entered.WaitOne(3000),"follow worker barrier");var old=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(old);Follow(e,a.Name,false);release.Set();Wait(()=>b.Submits==2&&a.Cancels==1,"off cancels only own entries");Check(a.Submits==1,"off immediate prevents queued submit");
   Follow(e,a.Name,true);Thread.Sleep(100);l.Emit(old);Thread.Sleep(100);Check(a.Submits==1,"reenable must not catch up observed leader order");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==2,"explicit clean follow copies fresh order");
  }
 }
 static void QueuedStartGuard(){
  foreach(bool stop in new[]{false,true}){
   var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);var drained=new ManualResetEvent(false);
   var l=new NinjaTrader.Cbi.Account{Name="Queued lead "+stop};var a=new NinjaTrader.Cbi.Account{Name="Queued follow "+stop};int calls=0;
   using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{if(Interlocked.Increment(ref calls)==1){entered.Set();release.WaitOne();}else drained.Set();},(n,r)=>{})){
    e.GuardedPause();Check(entered.WaitOne(3000),"worker blocked");e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});if(stop){e.StopFlat();e.GuardedPause();}else e.GuardedPause();release.Set();Check(drained.WaitOne(3000),"guard drained");Thread.Sleep(100);Check(!e.EntriesArmed,"queued Start must not overwrite immediate guard "+stop);
   }
  }
 }
 static void AtmMode(){
  foreach(bool mirror in new[]{false,true}){
   var l=new NinjaTrader.Cbi.Account{Name="Fake ATM lead "+mirror};var a=new NinjaTrader.Cbi.Account{Name="Fake ATM follower "+mirror};
   using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
    e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())},mirror);Wait(()=>e.EntriesArmed,"ATM mode arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"ATM entry copy");
    a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;lock(a.Positions)a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(a.Orders[0]);Drain(e);
    var exit=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"atm bracket");l.Emit(exit);Thread.Sleep(100);Check(a.Submits==(mirror?2:1),"ATM toggle controls nonmarket exit mirroring");
    if(!mirror){exit=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell);exit.OrderType=NinjaTrader.Cbi.OrderType.Market;l.Emit(exit);Wait(()=>a.Submits==2,"ATM off still copies market close");}
   }
  }
 }
 static void Lifecycle(){
  var l=new NinjaTrader.Cbi.Account{Name="Fake leader"};var a=new NinjaTrader.Cbi.Account{Name="Fake A"};var b=new NinjaTrader.Cbi.Account{Name="Fake B"};
  var logs=new List<string>();int locks=0;using(var engine=new CopierEngine(s=>{lock(logs)logs.Add(s);},t=>{},(attached,s)=>{},(name,reason)=>Interlocked.Increment(ref locks))){
   engine.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>engine.EntriesArmed,"arm");
   var entry=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(entry);l.Emit(entry);Wait(()=>a.Submits==1&&b.Submits==1,"single submits");Thread.Sleep(100);Check(a.Submits==1,"dedupe");
   lock(a.Positions)a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});lock(b.Positions)b.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Orders[0].Filled=2;b.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;b.Orders[0].Filled=2;a.Emit(a.Orders[0]);b.Emit(b.Orders[0]);Drain(engine);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"OCO_LONG_"+new string('x',100));l.Emit(stop);Wait(()=>a.Submits==2&&b.Submits==2,"exit copy");
   var target=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,stop.Oco);target.LimitPrice=110;l.Emit(target);Wait(()=>a.Submits==3&&b.Submits==3,"OCO target");
   Check(a.Orders[1].Oco==a.Orders[2].Oco,"same follower stable OCO");Check(a.Orders[1].Oco!=b.Orders[1].Oco,"account isolated OCO");
   engine.GuardedPause();var blocked=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(blocked);Thread.Sleep(100);Check(a.Submits==3,"pause blocks entries");
   a.Pnl=100;engine.Poll();Wait(()=>locks>0,"target durable lock");stop.LimitPrice=102;stop.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(stop);Wait(()=>a.Changes>0&&b.Changes>0,"locked protection price update");
   target.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(target);Wait(()=>a.Cancels==1&&b.Cancels==1,"cancel mirrors");
   engine.Flatten(new[]{l,a,b},inst,engine.Mode,true);Wait(()=>a.Flattens==1&&b.Flattens==1,"flatten");Thread.Sleep(100);Check(a.Submits==3&&b.Submits==3,"flatten leader cannot create copies");
  }
 }
 static void DelayedProtection(){
  var l=new NinjaTrader.Cbi.Account{Name="Fake delayed leader"};var a=new NinjaTrader.Cbi.Account{Name="Fake delayed follower"};
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"delayed arm");
   var entry=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4);l.Emit(entry);Wait(()=>a.Submits==1,"delayed entry");var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"bracket",4);l.Emit(stop);Thread.Sleep(100);Check(a.Submits==1,"exit waiting flat");
   // Order fill callback comes before Position collection update, which some adapters can do.
   a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Emit(a.Orders[0]);Thread.Sleep(100);
   lock(a.Positions)a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});e.Poll();Wait(()=>a.Submits==2,"late position must release waiting protection");Check(a.Orders[1].Quantity==2,"partial exposure caps exit");
   lock(a.Positions){a.Positions[0].Quantity=2;}a.Orders[0].Filled=2;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Emit(a.Orders[0]);
   stop.Quantity=4;stop.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(stop);Thread.Sleep(100);
   lock(a.Positions){a.Positions[0].Quantity=4;}a.Orders[0].Filled=4;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(a.Orders[0]);
   Wait(()=>a.Orders[1].Quantity==4,"protection expands as remaining owned entry fills");
  }
 }
 static void SubsetFlatten(){
  var l=new NinjaTrader.Cbi.Account{Name="Fake subset leader"};var a=new NinjaTrader.Cbi.Account{Name="Fake subset A"};var b=new NinjaTrader.Cbi.Account{Name="Fake subset B"};
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"subset arm");var entry=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(entry);Wait(()=>a.Submits==1&&b.Submits==1,"subset entry");
   foreach(var f in new[]{a,b}){lock(f.Positions)f.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});f.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;f.Orders[0].Filled=2;f.Emit(f.Orders[0]);}Drain(e);
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"subset flatten A");var exit=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"new protection");l.Emit(exit);Wait(()=>b.Submits==2,"unflattened follower retains NEW protective exits");Check(a.Submits==1,"flattened account excludes new exit");
  }
 }
 static void StartupAndDisconnect(){
  var l=new NinjaTrader.Cbi.Account{Name="Fake startup leader"};var a=new NinjaTrader.Cbi.Account{Name="Fake startup A"};int locked=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locked))){
   lock(a.Positions)a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings(),new RiskLatch())});Thread.Sleep(100);Check(!e.Attached,"pre-existing position refused");lock(a.Positions)a.Positions.Clear();
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=3},new RiskLatch())});Wait(()=>e.EntriesArmed,"startup clean arm");
   using(var other=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){other.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings(),new RiskLatch())});Thread.Sleep(100);Check(!other.Attached,"duplicate ownership refused");}
   var entry=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(entry);Wait(()=>a.Submits==1,"startup entry");e.StopFlat();Thread.Sleep(100);Check(e.Attached&&!e.EntriesArmed,"stop protective management retained");
   a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;e.Poll();Wait(()=>locked==1,"disconnect latched");a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Connected;l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Thread.Sleep(100);Check(a.Submits==1,"no reconnect catch-up");
  }
 }
 static void Isolation(){var l=new NinjaTrader.Cbi.Account{Name="Fake leader 2"};var a=new NinjaTrader.Cbi.Account{Name="Fake error",ThrowSubmit=true};var b=new NinjaTrader.Cbi.Account{Name="Fake good"};int locks=0;
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>Interlocked.Increment(ref locks))){e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"isolation arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>b.Submits==1&&locks==1,"isolated error");e.GuardedPause();}
  var live=new NinjaTrader.Cbi.Account{Name="Fake live",Provider=NinjaTrader.Cbi.Provider.Live};Check(CopierEngine.Listable(live),"live listed");
 }
 // S1: ResumeEntries after a guarded pause copies only LATER entries; entries the leader opened while paused stay uncopied (no catch-up);
 // existing exits keep being mirrored; resume is refused after any safety block (here: an unsupported leader order / leader disconnect).
 static void GuardedPauseThenResumeCopiesOnlyLaterEntries(){var l=Acc("rs lead");var a=Acc("rs follow");var logs=new List<string>();AccountTelemetry latest=null;
  var e=new CopierEngine(m=>{lock(logs)logs.Add(m);},t=>latest=t,(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   Check(!e.CanResume,"nothing to resume while copying");
   e.GuardedPause();Drain(e);Check(!e.EntriesArmed&&e.CanResume,"pause is resumable");
   var during=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);during.OrderId="rs-during";l.Emit(during);Drain(e);Check(a.Submits==0,"entry while paused not copied");
   e.ResumeEntries();Drain(e);Check(e.EntriesArmed&&!e.CanResume,"resumed");
   lock(logs)Check(logs.Any(m=>m.StartsWith("Resumed NEW entries")),"resume logged");
   during.OrderState=NinjaTrader.Cbi.OrderState.Working;during.LimitPrice=101;l.Emit(during);Drain(e);Check(a.Submits==0,"paused entry still not copied after resume (no catch-up)");
   var later=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);later.OrderId="rs-later";l.Emit(later);Wait(()=>a.Submits==1,"later entry copied");
   e.ResumeEntries();Drain(e);lock(logs)Check(logs.Any(m=>m=="Resume refused: entries are already on."),"double resume refused");
   // pause again, then a safety block: resume must stay refused
   e.GuardedPause();Drain(e);Check(e.CanResume,"pause again");
   var bad=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);bad.OrderId="rs-bad";bad.OrderType=NinjaTrader.Cbi.OrderType.Unsupported;l.Emit(bad);Drain(e);
   Check(!e.CanResume,"safety block is not resumable");
   e.ResumeEntries();Drain(e);Check(!e.EntriesArmed,"resume refused after safety block");
   lock(logs)Check(logs.Any(m=>m.StartsWith("Resume refused: entries were stopped by a safety block")),"refusal logged");
   e.GuardedPause();Drain(e);Check(!e.CanResume,"a later pause does not make a safety block resumable");
   e.ResumeEntries();Drain(e);Check(!e.EntriesArmed,"still refused");
  }finally{e.Dispose();}}
 static void ResumeRefusedAfterLeaderDisconnect(){var l=Acc("rd lead");var a=Acc("rd follow");var logs=new List<string>();
  var e=new CopierEngine(m=>{lock(logs)logs.Add(m);},t=>{},(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   e.GuardedPause();Drain(e);l.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;e.Poll();Drain(e);
   Check(!e.CanResume,"disconnect clears resumable pause");l.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Connected;
   e.ResumeEntries();Drain(e);Check(!e.EntriesArmed,"resume refused after disconnect");
   var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(o);Drain(e);Check(a.Submits==0,"nothing copied");
  }finally{e.Dispose();}}
 static void ResumeWithoutSessionRefused(){var logs=new List<string>();var e=new CopierEngine(m=>{lock(logs)logs.Add(m);},t=>{},(att,m)=>{},(n,r)=>{});
  try{e.GuardedPause();Drain(e);Check(!e.CanResume,"no session: pause not resumable");e.ResumeEntries();Drain(e);Check(!e.EntriesArmed,"no session: refused");
   lock(logs)Check(logs.Any(m=>m=="Resume refused: no managed session."),"logged");}finally{e.Dispose();}}
 // Telemetry: after a completed exit the follower reports ExitCompleted (closed, re-follow explicit); a user OFF never does.
 static void ExitCompletedTelemetryMarksClosedFollower(){var l=Acc("xc lead");var a=Acc("xc follow");var b=Acc("xc user off");AccountTelemetry la=null,lb=null;
  var e=new CopierEngine(m=>{},t=>{if(t.Name==a.Name)la=t;else if(t.Name==b.Name)lb=t;},(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1},new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=1},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   e.SetFollowing(b.Name,false);Drain(e);
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderId="xc-in";l.Emit(en);Wait(()=>a.Submits==1,"entry");
   var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(fi);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var ex=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);ex.OrderId="xc-out";l.Emit(ex);Wait(()=>a.Submits==2,"exit");
   var fx=a.Orders.Last();fx.Filled=1;fx.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Emit(fx);Drain(e);e.Poll();Drain(e);
   Check(la!=null&&!la.Following&&la.ExitCompleted,"closed follower reports ExitCompleted");
   Check(lb!=null&&!lb.Following&&!lb.ExitCompleted,"user OFF is not ExitCompleted");
   l.Positions.Clear();e.SetFollowing(a.Name,true);Drain(e);Check(la.Following&&!la.ExitCompleted,"re-follow clears it");
  }finally{e.Dispose();}}
 static NinjaTrader.Cbi.Account Acc(string name){return new NinjaTrader.Cbi.Account{Name=name};}
 static void OverlappingChangesOldEqualAckCannotReleaseReservation() { OverlappingEqualAck(0); }
 static void OverlappingSentChangesOldEqualAckCannotReleaseReservation() { OverlappingEqualAck(1); }
 static void OverlappingReturnedChangesOldEqualAckCannotReleaseReservation() { OverlappingEqualAck(2); }
 static void OverlappingAckCaptureIgnoresLaterWrapperMutation() { OverlappingEqualAck(3); }
 static void PositiveFillDuringOverlappingChangesPreservesReservation() { OverlappingEqualAck(4); }
 static void OverlappingEqualAck(int phase) {
  var l=Acc("overlap leader");var a=Acc("overlap follower");var e=Arm(l,a);
  var secondEntered=new ManualResetEvent(false);var secondRelease=new ManualResetEvent(false);
  var callbackEntered=new ManualResetEvent(false);var callbackRelease=new ManualResetEvent(false);
  try {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);Fill(a,4);Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"overlap first",2);l.Emit(stop);Drain(e);
   var exit=a.Orders[1];a.SuppressChangeAck=true;a.IgnoreChangeQuantity=2;
   a.ChangeEntered=new ManualResetEvent(false);a.ChangeRelease=new ManualResetEvent(false);
   a.ChangeHook=o=>{if(o.QuantityChanged==2){secondEntered.Set();Check(secondRelease.WaitOne(5000),"second reduction released");}};
   stop.Quantity=4;l.Emit(stop);Check(a.ChangeEntered.WaitOne(3000),"first increase4 blocked in provider");
   stop.Quantity=2;l.Emit(stop);
   // Pump only the engine: the provider is intentionally blocked.
   var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   var queued=new ManualResetEvent(false);Check(worker.Post(()=>queued.Set()),"amend marker");Check(queued.WaitOne(3000),"second request queued");
   var links=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   var link=links.Values.SelectMany(v=>v).Single(x=>x.Order==exit);
   Check(link.RequestedQuantity==2&&link.ReservedQuantity==4&&link.ChangesInFlight==2,"2-to-4-to-2 requests overlap");
   if(phase>0) {
    a.ChangeRelease.Set();Check(secondEntered.WaitOne(3000),"increase4 applied; reduction2 now pending");
    Check(exit.Quantity==4&&link.ChangesInFlight==1,"one larger applied but unacknowledged change");
    if(phase==2){secondRelease.Set();Drain(e);Check(link.ChangesInFlight==0,"both calls returned without ACK");}
   }
   if(phase==4) {
    exit.Filled=1;exit.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;SetPos(a,3);
    a.EmitCaptured(exit,4,1,NinjaTrader.Cbi.OrderState.PartFilled);
    var filled=new ManualResetEvent(false);Check(worker.Post(()=>filled.Set()),"fill marker");Check(filled.WaitOne(3000),"positive fill applied while reduction pending");
    Check(link.ObservedFilled==1,"captured fill retained");
   }
   if(phase==3) {
    Check(worker.Post(()=>{callbackEntered.Set();callbackRelease.WaitOne(5000);}),"callback processing barrier");Check(callbackEntered.WaitOne(3000),"callback worker blocked");
   }
   // Replay the OLD initial Working2 acknowledgement; it coincidentally equals the newest request.
   a.EmitCaptured(exit,2,0,NinjaTrader.Cbi.OrderState.Working);
   if(phase==3){exit.Quantity=2;exit.QuantityChanged=2;callbackRelease.Set();}
   var acked=new ManualResetEvent(false);Check(worker.Post(()=>acked.Set()),"old ack marker");Check(acked.WaitOne(3000),"old ack processed");
   bool retained=link.ReservedQuantity==4;
   if(phase==3)exit.Quantity=4; // a later wrapper mutation must not erase the earlier captured contradiction
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"overlap independent",2));
   var submitted=new ManualResetEvent(false);Check(worker.Post(()=>submitted.Set()),"independent exit marker");Check(submitted.WaitOne(3000),"independent exit considered");
   a.ChangeRelease.Set();secondRelease.Set();Drain(e);
   Console.WriteLine("phase="+phase+" retained="+retained+" working="+a.Orders.Where(o=>o.OrderAction==NinjaTrader.Cbi.OrderAction.Sell&&!NinjaTrader.Cbi.Order.IsTerminalState(o.OrderState)).Sum(o=>o.Quantity-o.Filled));
   Check(link.ObservedFilled==(phase==4?1:0),"older zero-fill ACK never revokes captured positive fill");
   Check(retained&&exit.Quantity==4&&a.Submits==2,"old equal ACK / no-op reduction cannot release reservation and allow working6 on owned4");
   // Positive control: a matching ACK with a coherently reduced wrapper releases the reserved capacity.
   a.IgnoreChangeQuantity=-1;a.SuppressChangeAck=false;exit.Quantity=2;a.EmitCaptured(exit,2,phase==4?1:0,phase==4?NinjaTrader.Cbi.OrderState.PartFilled:NinjaTrader.Cbi.OrderState.Working);Drain(e);
   Check(link.ReservedQuantity==2&&a.Submits==3&&a.Orders[2].Quantity==2,"fresh coherent ACK permits waiting protection to converge to2+2");
  } finally {a.ChangeRelease?.Set();secondRelease.Set();callbackRelease.Set();e.Dispose();}
 }
 // Issue #4: callbacks admitted during a blocking cleanliness read invalidate its earlier frontier.
 static void DisposeRechecksCallbacksAfterCleanRead() { CloseReadMustRetainCallbacks(true); }
 static void StopFlatRechecksCallbacksAfterCleanRead() { CloseReadMustRetainCallbacks(false); }
 static void DisposeRechecksAppliedFillAfterCleanRead() { CloseReadMustRetainCallbacks(true,false); }
 static void CleanDisposeStillStopsMailbox() {
  var l=Acc("clean dispose leader");var a=Acc("clean dispose follower");var e=Arm(l,a);
  e.Dispose();Check(!e.Attached,"unchanged clean session still disposes");
  var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
  Check(!worker.Post(()=>{}),"successful clean dispose stops admission");e.Dispose();
 }
 static void CloseReadMustRetainCallbacks(bool dispose,bool holdWorker=true) {
  var l=Acc("close frontier leader");var a=Acc("close frontier follower");var e=Arm(l,a);
  var cleanEntered=new ManualResetEvent(false);var cleanRelease=new ManualResetEvent(false);
  var workerEntered=new ManualResetEvent(false);var workerRelease=new ManualResetEvent(false);
  Thread closer=null;Exception closeError=null;
  try {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);
   var entry=a.Orders[0];entry.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(entry);Drain(e);
   Check(e.CanClose(),"zero-fill terminal entry is initially clean");
   var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   int readingThread=0,entered=0;
   l.OrdersReadHook=()=>{if(Thread.CurrentThread.ManagedThreadId==Volatile.Read(ref readingThread)&&Interlocked.Exchange(ref entered,1)==0){cleanEntered.Set();Check(cleanRelease.WaitOne(5000),"release cleanliness read");}};
   if(dispose) {
    if(holdWorker){Check(worker.Post(()=>{workerEntered.Set();workerRelease.WaitOne(5000);}),"worker barrier admitted");Check(workerEntered.WaitOne(3000),"worker held");}
    closer=new Thread(()=>{try{readingThread=Thread.CurrentThread.ManagedThreadId;e.Dispose();}catch(Exception ex){closeError=ex;}});closer.Start();
   } else {
    // StopFlat performs its cleanliness read on the worker itself.
    Check(worker.Post(()=>readingThread=Thread.CurrentThread.ManagedThreadId),"reader identity admitted");e.StopFlat();
   }
   Check(cleanEntered.WaitOne(3000),"close reads clean accounts after its initial frontier check");
   for(int i=0;i<130;i++) {
    entry.Filled=2;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(entry);
   }
   var pending=typeof(CopierEngine).GetField("pendingFollowerCallbacks",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
   if(holdWorker)Check((int)pending.GetValue(e)==130,"all 130 positive callback envelopes accepted while clean read is blocked");
   else {
    var beforeReturn=new ManualResetEvent(false);Check(worker.Post(()=>beforeReturn.Set()),"applied-fill marker admitted");Check(beforeReturn.WaitOne(3000),"all callbacks applied before cleanliness read returns");
    Check((int)pending.GetValue(e)==0,"applied evidence must block close even with no pending callbacks");
   }
   cleanRelease.Set();workerRelease.Set();if(closer!=null)Check(closer.Join(6000),"Dispose returns without abandoning pending callbacks");
   if(closeError!=null)throw closeError;
   // A marker must still be admitted after a refused close; it runs behind all accepted envelopes.
   var applied=new ManualResetEvent(false);Check(worker.Post(()=>applied.Set()),"refused close keeps mailbox accepting evidence");Check(applied.WaitOne(3000),"all queued callbacks applied");
   var links=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   var link=links.Values.SelectMany(v=>v).Single();
   Check(e.Attached&&!e.EntriesArmed&&!e.CanClose(),"late positive evidence retains disarmed ownership/session");
   Check(link.ObservedFilled==2&&link.ExecutionEvidence.Count(x=>x.Filled==2)==130,"every accepted immutable positive envelope retained");
   Check((int)pending.GetValue(e)==0,"accepted callbacks finish their pending counters");
  } finally {cleanRelease.Set();workerRelease.Set();l.OrdersReadHook=null;if(closer!=null)closer.Join(6000);e.Dispose();}
 }
 // Issue #4: supported shutdown paths cannot detach while provider completion is unresolved.
 static void UnresolvedSubmitRefusesStopAndDispose() {
  var l=Acc("completion lead");var a=Acc("completion follower");
  a.SubmitEntered=new ManualResetEvent(false);a.SubmitRelease=new ManualResetEvent(false);
  var e=Arm(l,a);int session=e.SessionGeneration;
  try {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));
   Check(a.SubmitEntered.WaitOne(3000),"provider submit entered");
   e.StopFlat();e.Dispose();
   var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   var stopped=new ManualResetEvent(false);
   Check(worker.Post(()=>stopped.Set()),"refused Dispose retains mailbox");Check(stopped.WaitOne(3000),"Stop processed");
   Check(e.Attached&&e.SessionGeneration==session&&!e.EntriesArmed,"unresolved call retains the disarmed session");
   Check(e.ProviderCallsInFlight==1&&!e.CanClose(),"provider completion still owns its in-flight count");
   a.SubmitRelease.Set();Drain(e);
   Check(e.ProviderCallsInFlight==0&&a.Submits==1,"accepted submit completes exactly once");
   Check(e.Attached&&!e.CanClose(),"working order evidence still prevents detach after completion");
   a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(a.Orders[0]);Drain(e);
   e.StopFlat();Drain(e);Check(!e.Attached,"terminal acknowledgement permits stop");
  } finally {a.SubmitRelease.Set();e.Dispose();}
 }
 // Retain an actual subscribed follower delegate, then invoke it after a supported clean restart.
 // This is a late callback test, not a claim that forced detach during a provider call is supported.
 static void DetachedFollowerCallbackCannotMutateRestart() {
  var l=Acc("late callback lead");var a=Acc("late callback follower");int locks=0;
  var e=Arm(l,a,null,(n,r)=>Interlocked.Increment(ref locks));
  try {
   var stale=(EventHandler<NinjaTrader.Cbi.OrderEventArgs>)typeof(NinjaTrader.Cbi.Account).GetField("OrderUpdate",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(a);
   int oldSession=e.SessionGeneration;e.StopFlat();Drain(e);Check(!e.Attached,"clean stop");
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Drain(e);
   Check(e.EntriesArmed&&e.SessionGeneration!=oldSession,"new session armed");
   var late=LeaderOrder(a,NinjaTrader.Cbi.OrderAction.Buy);late.Filled=2;late.OrderState=NinjaTrader.Cbi.OrderState.Filled;
   stale(a,new NinjaTrader.Cbi.OrderEventArgs{Order=late,OrderState=late.OrderState,Quantity=2,Filled=2});Drain(e);
   Check(locks==0&&e.CanClose()&&e.ProviderCallsInFlight==0,"old callback cannot lock or dirty the new session");
   Check(a.Submits==0&&a.Cancels==0&&a.Flattens==0,"old callback cannot issue commands");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Check(a.Submits==1,"current leader callback still copies");
   // Positive control: the current follower delegate must still reject unknown activity.
   a.Emit(late);Drain(e);Check(locks==1&&!e.CanClose(),"current unknown follower callback still locks");
  } finally {e.Dispose();}
 }
 static CopyLink ExitLink(CopierEngine e,NinjaTrader.Cbi.Order order) {
  var links=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
  return links.Values.SelectMany(v=>v).Single(x=>x.Order==order);
 }
 // Issue #2: Position ahead of captured fills never authorizes adopting the excess lots.
 static void PositionAheadProtectsOnlyCapturedOwnedLots() {
  var l=Acc("frontier ahead lead");var a=Acc("frontier ahead follower");int locks=0;
  using(var e=Arm(l,a,null,(n,r)=>Interlocked.Increment(ref locks))) {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);
   Fill(a,2);Drain(e);SetPos(a,4);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"ahead protection",4);l.Emit(stop);Drain(e);
   Check(a.Submits==2&&a.Orders[1].Quantity==2,"Position4 cannot authorize protection beyond captured owned2");
   Check(locks==1,"unexplained excess Position locks the follower");
   stop.Quantity=6;stop.LimitPrice=99;l.Emit(stop);Drain(e);
   int[] sent;lock(a.ChangeQuantities)sent=a.ChangeQuantities.ToArray();
   Check(sent.Length==1&&sent.All(q=>q==2),"every outbound Change stays within owned2; "+Sent(a));
   Check(a.Submits==2&&a.Flattens==0,"no catch-up entry or flatten for unknown excess");
  }
 }
 // Returning or throwing after Change is not a callback acknowledgement of released capacity.
 static void NoAckChangeRetainsReservationUntilCallback() { UnknownChangeRetainsReservation(false); }
 static void AcceptedThenThrowChangeRetainsReservation() { UnknownChangeRetainsReservation(true); }
 static void IndependentExitWaitsForCapturedReductionAck(){UnknownChangeRetainsReservation(false,true);}
 static void UnknownChangeRetainsReservation(bool throws,bool noOco=false) {
  var l=Acc("unknown change lead");var a=Acc("unknown change follower");int locks=0;
  using(var e=Arm(l,a,null,(n,r)=>Interlocked.Increment(ref locks))) {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);Fill(a,4);Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,noOco?"":"first reserve",4);l.Emit(stop);Drain(e);
   var link=ExitLink(e,a.Orders[1]);Check(link.ReservedQuantity==4,"initial acknowledged reserve4");
   a.SuppressChangeAck=true;a.ThrowChangeAfterApply=throws;
   stop.Quantity=2;stop.LimitPrice=99;l.Emit(stop);Drain(e);
   Check(a.Changes==1&&a.Orders[1].Quantity==2,"fake accepted the 2-lot change without callback");
   Check(link.RequestedQuantity==2&&link.ReservedQuantity==4,"mutable wrapper/return/throw must not release acknowledged reserve4");
   var other=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,noOco?"":"independent reserve",2);l.Emit(other);Drain(e);
   for(int i=0;i<3;i++){e.Poll();Drain(e);}
   Check(a.Submits==2,"independent exit cannot spend unacknowledged capacity");
   Check(a.Changes==1&&a.Cancels==0&&a.Flattens==0,"poll never retries an uncertain reduction or cancels protection");
   Check(locks==(throws?1:0),"accepted-then-throw locks; missing callback alone is not a new policy");
   int[] sent;lock(a.ChangeQuantities)sent=a.ChangeQuantities.ToArray();Check(sent.Length==1&&sent[0]==2,"exact outbound quantity trace");
   if(!throws) {
    a.SuppressChangeAck=false;a.Emit(a.Orders[1]);Drain(e);
    Check(link.ReservedQuantity==2&&a.Submits==3&&a.Orders[2].Quantity==2,"captured callback releases reserve and waiting protection converges");
   } else Check(link.ReservedQuantity==4,"unknown accepted-then-throw keeps conservative reservation");
  }

 }
 static void QueuedLargerChangeOldEqualAckRetainsCapacity() {
  var l=Acc("queued leader");var a=Acc("queued follower");var e=Arm(l,a);
  try {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);Fill(a,4);Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"queued stop",2);l.Emit(stop);Drain(e);var exit=a.Orders[1];
   a.SuppressChangeAck=true;a.IgnoreChangeQuantity=2;a.ChangeEntered=new ManualResetEvent(false);a.ChangeRelease=new ManualResetEvent(false);
   stop.LimitPrice+=1;l.Emit(stop);Check(a.ChangeEntered.WaitOne(3000),"price-only Change holds dispatcher at quantity2");
   stop.Quantity=4;l.Emit(stop);stop.Quantity=2;l.Emit(stop);
   var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   Action pump=()=>{var done=new ManualResetEvent(false);Check(worker.Post(()=>done.Set()),"marker admitted");Check(done.WaitOne(3000),"marker processed");};pump();
   var links=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   var link=links.Values.SelectMany(v=>v).Single(x=>x.Order==exit);
   Check(link.ChangesInFlight==3&&link.ReservedQuantity==4&&link.RequestedQuantity==2,"increase and reduction queued behind price Change");
   Check(exit.Quantity==2&&exit.QuantityChanged==2,"neither mutable quantity reveals queued increase4");
   a.Emit(exit);pump();bool retained=link.ReservedQuantity==4;
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"queued independent",2));pump();
   a.ChangeRelease.Set();Drain(e);
   Console.WriteLine("retained="+retained+" working="+a.Orders.Where(o=>o.OrderAction==NinjaTrader.Cbi.OrderAction.Sell).Sum(o=>o.Quantity-o.Filled));
   Check(retained&&a.Submits==2,"old equal ACK cannot spend capacity reserved for queued larger Change");
   a.IgnoreChangeQuantity=-1;a.SuppressChangeAck=false;exit.Quantity=2;a.Emit(exit);Drain(e);
   Check(link.ReservedQuantity==2&&a.Submits==3,"consistent post-completion ACK releases waiting protection");
  } finally {a.ChangeRelease?.Set();e.Dispose();}
 }
 static void DisposeRechecksEvidenceQueuedAfterCallerCheck() {
  var l=Acc("dispose commit leader");var a=Acc("dispose commit follower");var e=Arm(l,a);
  var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);var finished=new ManualResetEvent(false);
  try {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);var entry=a.Orders[0];entry.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(entry);Drain(e);
   Check(e.CanClose(),"clean before caller Dispose check");
   var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   Check(worker.Post(()=>{entered.Set();release.WaitOne(5000);}),"worker barrier");Check(entered.WaitOne(3000),"worker blocked");
   var closer=new Thread(()=>{e.Dispose();finished.Set();});closer.Start();
   var queue=(Queue<Action>)typeof(SerialWorker).GetField("queue",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(worker);
   var gate=typeof(SerialWorker).GetField("gate",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(worker);
   Wait(()=>{lock(gate)return queue.Count>0;},"Dispose continuation queued after caller check");
   // Even a callback refused by an already-stopped mailbox must invalidate closure, not erase ownership.
   entry.Filled=2;a.Emit(entry);release.Set();Check(finished.WaitOne(4000),"Dispose returns");Thread.Sleep(50);
   Check(e.Attached&&!e.EntriesArmed&&!e.CanClose(),"late positive evidence retains session and ownership");
   Check(worker.Post(()=>{}),"refused close keeps mailbox admission alive");
   Drain(e);var links=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   Check(links.Values.SelectMany(v=>v).Single(x=>x.Order==entry).ObservedFilled==2,"accepted late fill applied");
  } finally {release.Set();e.Dispose();}
 }
 static CopierEngine Arm(NinjaTrader.Cbi.Account l,NinjaTrader.Cbi.Account a,Action<AccountTelemetry> tele=null,Action<string,string> persist=null){var e=new CopierEngine(s=>{},tele??(t=>{}),(attached,s)=>{},persist??((n,r)=>{}));e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");return e;}
 static void Drain(CopierEngine e){var f=typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);var w=(SerialWorker)f.GetValue(e);Action pump=()=>{var done=new ManualResetEvent(false);w.Post(()=>done.Set());Check(done.WaitOne(3000),"drain");};
  // Provider calls run on per-account threads and complete back on the engine worker: settle both.
  for(int i=0;i<300;i++){pump();if(e.ProviderCallsInFlight==0){pump();if(e.ProviderCallsInFlight==0)return;}else Thread.Sleep(3);}}
 static void Fill(NinjaTrader.Cbi.Account a,int qty,bool position=true){var o=a.Orders[0];o.Filled=qty;o.OrderState=o.Quantity==qty?NinjaTrader.Cbi.OrderState.Filled:NinjaTrader.Cbi.OrderState.PartFilled;if(position)a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=qty,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(o);}
 // User misuse: the leader account must never also be a follower, by identity or by name.
 static void LeaderAlsoFollowerIsRefused(){
  var l=Acc("misuse lead");var other=Acc("misuse other");var sameName=Acc("misuse lead");
  foreach(var follower in new[]{l,sameName}){
   using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
    e.Start(l,inst,new[]{Tuple.Create(follower,new RiskSettings{MaxContracts=10},new RiskLatch()),Tuple.Create(other,new RiskSettings{MaxContracts=10},new RiskLatch())});
    Drain(e);Thread.Sleep(150);
    Check(!e.Attached&&!e.EntriesArmed,"Start must be refused when the leader is also a follower (identity or same name)");
    Check(l.Submits==0&&other.Submits==0,"nothing may be submitted");
   }
  }
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(other,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"valid control must still start");
  }
 }
 // User misuse: the same follower listed twice must be refused as a whole.
 static void DuplicateFollowerListIsRefused(){
  var l=Acc("dup lead");var a=Acc("dup follow");
  using(var e=new CopierEngine(s=>{},t=>{},(attached,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch()),Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});
   Drain(e);Thread.Sleep(150);Check(!e.Attached&&!e.EntriesArmed,"duplicate follower must refuse Start");
  }
 }
 static void SetPos(NinjaTrader.Cbi.Account a,int q){lock(a.Positions){a.Positions[0].Quantity=q;}}
 static string Sent(NinjaTrader.Cbi.Account a){int[] s;lock(a.ChangeQuantities)s=a.ChangeQuantities.ToArray();return "["+string.Join(",",s)+"]";}
 // F01 reviewer counterexample R7: two independent (non-OCO) stops 2+2, owned 4, Position lags to 3. Neither stop may shrink.
 static void F01TwoIndependentExitsNeverShrinkOnPositionLag(){
  var l=Acc("f01c lead");var a=Acc("f01c follow");
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,4);Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"f01c A",2));Wait(()=>a.Submits==2,"A");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"f01c B",2));Wait(()=>a.Submits==3,"B");Drain(e);
   Check(a.Orders[1].Quantity==2&&a.Orders[2].Quantity==2,"A,B acknowledged at 2+2");
   SetPos(a,3);e.Poll();Drain(e);e.Poll();Drain(e);
   int[] s;lock(a.ChangeQuantities)s=a.ChangeQuantities.ToArray();
   Check(s.All(q=>q>=2)&&a.Orders[1].Quantity>=2&&a.Orders[2].Quantity>=2,"no stop below its acknowledged 2 while owned=4; sent="+Sent(a)+" A="+a.Orders[1].Quantity+" B="+a.Orders[2].Quantity);
  }
 }
 // F01 reviewer finding R2: during a Position lag a leader PRICE-only move must still reach the follower, without shrinking quantity.
 static void F01PriceMoveStillForwardedDuringPositionLag(){
  var l=Acc("f01d lead");var a=Acc("f01d follow");
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,4);Drain(e);
   var ls=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"f01d br",4);l.Emit(ls);Wait(()=>a.Submits==2,"stop");Drain(e);var stop=a.Orders[1];
   SetPos(a,1);ls.LimitPrice=99;ls.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(ls);Drain(e);e.Poll();Drain(e);
   Check(stop.LimitPrice==99&&stop.Quantity>=4,"price move forwarded while quantity stays >=4; price="+stop.LimitPrice+" qty="+stop.Quantity+" sent="+Sent(a));
  }
 }
 // Reviewer R1/R11: a lagging Position must NOT latch the account (availability) and must NOT cancel protection.
 static void F01PositionLagDoesNotLockOrCancel(){
  var l=Acc("f01e lead");var a=Acc("f01e follow");AccountTelemetry t=null;int locks=0;
  using(var e=Arm(l,a,x=>t=x,(n,r)=>locks++)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,4);Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"f01e br",4));Wait(()=>a.Submits==2,"stop");Drain(e);var stop=a.Orders[1];
   SetPos(a,2);e.Poll();Drain(e);e.Poll();Drain(e);
   Check(locks==0,"a transient Position lag must not write a durable latch; locks="+locks);
   Check(stop.OrderState==NinjaTrader.Cbi.OrderState.Working&&stop.Quantity==4&&a.Cancels==0,"protection untouched: state="+stop.OrderState+" qty="+stop.Quantity+" cancels="+a.Cancels);
  }
 }
 // Once Position catches up with owned evidence, a legitimate leader reduction is applied again (no permanent freeze).
 static void F01ReductionAppliedAfterPositionCatchesUp(){
  var l=Acc("f01f lead");var a=Acc("f01f follow");
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,4);Drain(e);
   var ls=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"f01f br",4);l.Emit(ls);Wait(()=>a.Submits==2,"stop");Drain(e);var stop=a.Orders[1];
   SetPos(a,2);ls.Quantity=2;ls.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(ls);Drain(e);e.Poll();Drain(e);
   Check(stop.Quantity==4,"while Position lags the exit is not shrunk; qty="+stop.Quantity);
   SetPos(a,4);e.Poll();Drain(e);
   Check(stop.Quantity==2,"after Position agrees with owned the leader's reduction to 2 is applied; qty="+stop.Quantity+" sent="+Sent(a));
  }
 }
 // Mailbox: a follower callback refused by a stopped worker must not leave the pending-callback counter raised forever.
 static void RefusedFollowerCallbackDoesNotStrandPendingCounter(){
  var l=Acc("mb lead");var a=Acc("mb follow");
  var e=Arm(l,a);
  l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==1,"entry");
  var wf=typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
  var worker=(SerialWorker)wf.GetValue(e);
  var pf=typeof(CopierEngine).GetField("pendingFollowerCallbacks",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
  worker.Dispose(); // mailbox stops: later Post calls are refused
  int before=(int)pf.GetValue(e);
  var o=a.Orders[0];o.Filled=1;o.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Emit(o);
  Thread.Sleep(150);
  int after=(int)pf.GetValue(e);
  Check(after==before,"a callback the stopped mailbox refused must not stay counted as pending; before="+before+" after="+after);
 }
 // Mailbox: a Poll refused by a stopped worker must not leave the poll-pending flag stuck, or every later Poll is silently skipped.
 static void RefusedPollDoesNotStickPollPending(){
  var l=Acc("mbp lead");var a=Acc("mbp follow");
  var e=Arm(l,a);
  var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
  var pp=typeof(CopierEngine).GetField("pollPending",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
  worker.Dispose();
  e.Poll();Thread.Sleep(100);
  Check((int)pp.GetValue(e)==0,"a Poll the stopped mailbox refused must clear the pending flag; flag="+pp.GetValue(e));
 }
 // Mailbox: SetFollowing raises FollowGeneration before Post. If the stopped mailbox refuses it, the processed generation
 // must still catch up, or the UI row stays pending forever. A refused request must never be treated as "following".
 static void RefusedSetFollowingDoesNotStrandProcessedGeneration(){
  var l=Acc("mbs lead");var a=Acc("mbs follow");
  var e=Arm(l,a);
  var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
  worker.Dispose();
  foreach(bool on in new[]{false,true}){
   int request=e.SetFollowing(a.Name,on);Thread.Sleep(50);
   var view=(System.Collections.IEnumerable)typeof(CopierEngine).GetField("followerView",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   object f=null;foreach(var x in view){f=x;break;}
   Check(f!=null,"follower view present");
   var t=f.GetType();
   int processed=(int)t.GetField("ProcessedFollowGeneration").GetValue(f);bool following=(bool)t.GetField("Following").GetValue(f);
   Check(request>0,"request id returned: "+request);
   Check(processed>=request,"refused request "+request+" (on="+on+") must still be marked processed; processed="+processed);
   Check(!following,"a refused request must never leave the account following (on="+on+")");
  }
 }
 // Mailbox refusal must release the request and leave no reconciliation hold.
 static void RefusedFlattenReleasesPendingCount(){
  var l=Acc("mbf lead");var a=Acc("mbf follow");
  var e=Arm(l,a);
  var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
  worker.Dispose();
  e.Flatten(new[]{a},inst,e.Mode);Thread.Sleep(100);
  Check(!e.PendingFlatten,"no pending request after mailbox refusal");
  Check(a.Flattens==0,"a refused Flatten must not have reached the account; flattens="+a.Flattens);
 }
 static NinjaTrader.Cbi.Order LeaderLimit(NinjaTrader.Cbi.Account l,NinjaTrader.Cbi.OrderAction act,string oco,int qty,double price){var o=LeaderOrder(l,act,oco,qty);o.LimitPrice=price;return o;}
 static NinjaTrader.Cbi.Order[] Snap(NinjaTrader.Cbi.Account a){lock(a.Orders)return a.Orders.ToArray();}
 static string Probe(NinjaTrader.Cbi.Account a){return "submits="+a.Submits+" cancels="+a.Cancels+" orders=["+string.Join(";",Snap(a).Select(o=>o.Name+" q="+o.Quantity+" f="+o.Filled+" "+o.OrderState))+"]";}
 // Issue #3 scenario 1: entry 4 split into groups A (2) and B (2), both groups already protected. Fill A's target fully.
 // A's stop must go; B's stop and target must stay working.
 static NinjaTrader.Cbi.Order ClaimEntry(CopyLink link) {
  var group=typeof(CopyLink).GetField("Group").GetValue(link);
  var claims=(System.Collections.IEnumerable)group.GetType().GetField("Claims").GetValue(group);
  object claim=claims.Cast<object>().Single();var entry=(CopyLink)claim.GetType().GetField("Entry").GetValue(claim);return entry.Order;
 }
 static void GroupRetirementRechecksProviderDispatchFrontier() {
  var l=Acc("dispatch frontier leader");var a=Acc("dispatch frontier follower");int locks=0;var messages=new List<string>();
  using(var e=new CopierEngine(x=>{lock(messages)messages.Add(x);},x=>{},(x,y)=>{},(x,y)=>locks++)) {
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);Fill(a,4);Drain(e);
   foreach(string group in new[]{"frontier A","frontier B"}){l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,group,2,98));l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,group,2,110));Drain(e);}
   var target=a.Orders[2];var stop=a.Orders[1];var other=a.Orders[3];
   var dispatcher=ExitLink(e,stop).Follower.Dispatcher;var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);
   dispatcher.Post(()=>{entered.Set();release.WaitOne();});Check(entered.WaitOne(3000),"provider queue barrier");
   target.Filled=2;target.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(target);
   var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var applied=new ManualResetEvent(false);worker.Post(()=>applied.Set());Check(applied.WaitOne(3000),"completion proof applied");
   other.Filled=1;other.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(other);
   release.Set();Drain(e);
   Check(messages.Any(x=>x.Contains("group support frontier changed before cancel authorization")),"changed frontier must veto stale queued authorization before re-proving it");
   Check(a.Cancels==1&&stop.OrderState==NinjaTrader.Cbi.OrderState.Cancelled,"new settled proof retires exhausted A without stranding B; "+Probe(a));
   Check(ExitLink(e,target).ObservedFilled==2&&ExitLink(e,other).ObservedFilled==1,"veto does not discard either group's positive evidence");
  }
 }
 static void IndependentEntryOwnershipKeepsOtherGroupWaitingProtection() {
  var l=Acc("independent lot leader");var a=Acc("independent lot follower");
  using(var e=Arm(l,a)) {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Drain(e);Fill(a,2);Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Drain(e);var second=a.Orders[1];second.Filled=1;second.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Emit(second);Drain(e);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"independent A",2,98));l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"independent A",2,110));Drain(e);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"independent B",2,97));Drain(e);Check(a.Submits==4,"B waits while Position lags its captured entry lot");
   var target=a.Orders.Single(x=>x.LimitPrice==110);target.Filled=2;target.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(target);Drain(e);e.Poll();Drain(e);
   var b=a.Orders.Single(x=>x.LimitPrice==97);Check(b.Quantity==1&&b.OrderState==NinjaTrader.Cbi.OrderState.Working,"A completion preserves and admits B's explicitly requested waiting protection");
   Check(second.OrderState==NinjaTrader.Cbi.OrderState.PartFilled&&a.Cancels==1,"A retires only its own sibling, never B's independent pending entry");
   Check(ClaimEntry(ExitLink(e,target))==a.Orders[0]&&ClaimEntry(ExitLink(e,b))==second,"fixed FIFO ordinal ownership distinguishes copied entries");
  }
 }
 static void WaitingGroupSubmitRechecksLeaderFrontier() {
  var l=Acc("waiting frontier leader");var a=Acc("waiting frontier follower");
  using(var e=Arm(l,a)) {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);Fill(a,2);Drain(e);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"waiting frontier A",2,110));Drain(e);
   var waiting=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"waiting frontier B",2,98);l.Emit(waiting);Drain(e);
   var target=a.Orders[1];target.Filled=2;target.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Emit(target);Drain(e);
   var dispatcher=ExitLink(e,target).Follower.Dispatcher;var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);
   dispatcher.Post(()=>{entered.Set();release.WaitOne();});Check(entered.WaitOne(3000),"waiting submit provider barrier");
   var entry=a.Orders[0];entry.Filled=4;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);
   var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var applied=new ManualResetEvent(false);worker.Post(()=>applied.Set());Check(applied.WaitOne(3000),"waiting submit proof queued");
   waiting.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(waiting);release.Set();Drain(e);e.Poll();Drain(e);
   Check(a.Submits==2&&a.SubmitAttempts==2,"changed leader frontier vetoes stale queued protection before any Submit call");
   Check(UnprotectedNow(e)==2,"cancelled leader intent is not reported as actual protection");
  }
 }
 static void ReauthorizedGroupOrderStillAcceptsLeaderCancel(){
  var l=Acc("reprice leader");var a=Acc("reprice follower");
  using(var e=Arm(l,a))using(var release=new ManualResetEvent(false)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);
   var target=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"group",2,110);
   Check(FollowerOf(e).Dispatcher.Post(()=>release.WaitOne(5000)),"hold provider queue");
   try{
    l.Emit(target);Pump(e);Check(a.Creates==2&&a.Submits==1,"first target queued");
    target.LimitPrice=111;l.Emit(target);Pump(e);
   }finally{release.Set();}
   Drain(e);var copy=a.Orders.Last();
   Check(a.Creates==3&&a.SubmitAttempts==2&&copy.LimitPrice==111,"only the repriced target reached the provider");
   target.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(target);Drain(e);e.Poll();Drain(e);
   Check(a.CancelAttempts==1&&copy.OrderState==NinjaTrader.Cbi.OrderState.Cancelled,"cancel the accepted replacement exactly once; "+Probe(a));
  }
 }
 static void WithdrawnQueuedGroupNeverCallsProvider(){CheckWithdrawnExit("group");}
 static void WithdrawnQueuedIndependentExitNeverCallsProvider(){CheckWithdrawnExit("");}
 static void CheckWithdrawnExit(string oco){
  var l=Acc("withdraw leader");var a=Acc("withdraw follower");
  using(var e=Arm(l,a))using(var release=new ManualResetEvent(false)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);
   var target=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,oco,2,110);
   Check(FollowerOf(e).Dispatcher.Post(()=>release.WaitOne(5000)),"hold provider queue");
   ManualResetEvent worker=null;
   try{
    l.Emit(target);Pump(e);target.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(target);Pump(e);
    Check(e.ProviderCallsInFlight==2,"both submit and cancel queued");
    HoldWorker(e,out worker);release.Set();
    using(var done=new ManualResetEvent(false)){
     Check(FollowerOf(e).Dispatcher.Post(()=>done.Set())&&done.WaitOne(3000),"provider queue drained before worker completions");
    }
   }finally{release.Set();if(worker!=null)worker.Set();}
   Drain(e);
   Check(a.SubmitAttempts==1&&a.CancelAttempts==0,"a locally refused order must never reach Submit or Cancel");
  }
 }
 static void CancelledGroupAckReleasesOnlyUnconsumedClaims() {
  foreach(bool partial in new[]{false,true}) {
   var l=Acc("cancel claims leader "+partial);var a=Acc("cancel claims follower "+partial);a.AsyncCancel=true;
   using(var e=Arm(l,a)) {
    l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Drain(e);Fill(a,2);Drain(e);
    var first=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"cancel claims A",2,99);l.Emit(first);Drain(e);var old=a.Orders[1];
    int held=2;if(partial){old.Filled=1;old.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;SetPos(a,1);a.Emit(old);Drain(e);held=1;}
    first.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(first);Drain(e);
    l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"cancel claims B",held,98));Drain(e);e.Poll();Drain(e);
    Check(a.Submits==2,"unacknowledged cancellation cannot transfer group ownership");
    old.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;e.Poll();Drain(e);Check(a.Submits==2,"mutable terminal wrapper is not a release certificate");
    a.Emit(old);Drain(e);e.Poll();Drain(e);
    Check(a.Submits==3&&a.Orders[2].Quantity==held,"captured cancellation releases only unused group lots");
    var other=ExitLink(e,a.Orders[2]);Check(ClaimField(other,"First")==2-held&&ClaimField(other,"Count")==held,"new group never adopts consumed prefix");
    Check(UnprotectedNow(e)==0,"replacement protection covers the remaining held lots");
   }
  }
 }
 static void UnknownSameOcoActivityCannotCertifyGroupRetirement() {
  var l=Acc("unknown group leader");var a=Acc("unknown group follower");
  using(var e=Arm(l,a)) {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);Fill(a,4);Drain(e);
   foreach(string group in new[]{"unknown A","unknown B"})foreach(double price in new[]{98.0,110.0})l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,group,2,price));Drain(e);
   var stop=a.Orders[1];var target=a.Orders[2];var other=a.Orders[3];
   var manual=LeaderLimit(a,NinjaTrader.Cbi.OrderAction.Sell,stop.Oco,1,120);manual.Name="SyntheticManual";manual.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Orders.Add(manual);a.Emit(manual);Drain(e);
   target.Filled=2;target.OrderState=NinjaTrader.Cbi.OrderState.Filled;SetPos(a,2);a.Emit(target);Drain(e);e.Poll();Drain(e);
   Check(a.Cancels==0&&stop.OrderState==NinjaTrader.Cbi.OrderState.Working&&other.OrderState==NinjaTrader.Cbi.OrderState.Working,"unknown same-OCO work invalidates allocation support, never retires sole protection");
   Check(a.Submits==5&&a.Flattens==0,"unknown activity is never adopted or automatically recovered");
  }
 }
 static void OlderWorkingCallbackKeepsEntryOwnershipCertificate() {
  var l=Acc("old entry proof leader");var a=Acc("old entry proof follower");
  using(var e=Arm(l,a)) {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);var entry=a.Orders[0];
   entry.Filled=0;entry.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(entry);Drain(e);
   entry.Filled=2;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"old entry proof",2,98));Drain(e);
   Check(a.Submits==2&&a.Orders[1].Quantity==2,"older zero-fill Working callback cannot destroy positive entry ownership");
   Check(ExitLink(e,entry).ObservedFilled==2&&ClaimEntry(ExitLink(e,a.Orders[1]))==entry,"retain terminal positive proof and its fixed entry identity");
  }
 }
 static void EntryAmendBeforeSubmitAckIsApplied() {
  var l=Acc("early amend leader");var a=Acc("early amend follower");a.SubmitEntered=new ManualResetEvent(false);a.SubmitRelease=new ManualResetEvent(false);
  using(var e=new CopierEngine(x=>{},x=>{},(x,y)=>{},(x,y)=>{})) {
   try {
    e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{Ratio=.25,MaxContracts=10},new RiskLatch())});Drain(e);
    var entry=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4);l.Emit(entry);Check(a.SubmitEntered.WaitOne(3000),"pending Submit barrier");
    entry.Quantity=1;entry.Filled=1;entry.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;l.Emit(entry);
    var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var queued=new ManualResetEvent(false);worker.Post(()=>queued.Set());Check(queued.WaitOne(3000),"early amend captured before Submit ACK");
    a.SubmitRelease.Set();Drain(e);
    Check(a.Submits==1&&a.Cancels==1&&a.Orders[0].OrderState==NinjaTrader.Cbi.OrderState.Cancelled,"captured acceptance applies deferred zero-desired amend exactly once");
   }finally{a.SubmitRelease.Set();}
  }
 }
 static int ClaimField(CopyLink link,string field) {
  object group=typeof(CopyLink).GetField("Group").GetValue(link);
  if(field=="Quota")return (int)group.GetType().GetField(field).GetValue(group);
  var claims=((System.Collections.IEnumerable)group.GetType().GetField("Claims").GetValue(group)).Cast<object>().ToArray();
  return claims.Length==0?0:(int)claims.Single().GetType().GetField(field).GetValue(claims.Single());
 }
 static void GroupClaimReductionRequiresCapturedAck() {
  foreach(bool partial in new[]{false,true}) {
   var l=Acc("claims leader "+partial);var a=Acc("claims follower "+partial);
   using(var e=Arm(l,a)) {
    l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);Fill(a,4);Drain(e);
    var first=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"claims A",4,99);l.Emit(first);Drain(e);var exit=a.Orders[1];var link=ExitLink(e,exit);
    if(partial){exit.Filled=1;exit.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;SetPos(a,3);a.Emit(exit);Drain(e);}
    a.SuppressChangeAck=true;first.Quantity=2;l.Emit(first);Drain(e);
    l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"claims B",2,98));Drain(e);e.Poll();Drain(e);
    Check(a.Submits==2&&ClaimField(link,"Quota")==4,"wrapper mutation/returned Change cannot release allocated ordinals");
    a.SuppressChangeAck=false;a.Emit(exit);Drain(e);e.Poll();Drain(e);
    Check(a.Submits==3&&a.Orders[2].Quantity==2,"captured reduction transfers only remaining unconsumed capacity");
    var other=ExitLink(e,a.Orders[2]);
    Check(ClaimField(link,"Quota")==2&&ClaimField(link,"First")==0&&ClaimField(link,"Count")==2,"A retains consumed prefix and one fixed claim");
    Check(ClaimField(other,"First")==2&&ClaimField(other,"Count")==2,"B receives disjoint unused suffix, never A's consumed lot");
    Check(UnprotectedNow(e)==0,"complete reduced plan covers all remaining owned lots");
   }
  }
 }
 static void FractionalGroupsCoverEveryIntegerLot() {
  foreach(double ratio in new[]{0.1,0.25,0.3,0.5,0.75,1.5}) {
   var l=Acc("fraction leader "+ratio);var a=Acc("fraction follower "+ratio);
   using(var e=new CopierEngine(x=>{},x=>{},(x,y)=>{},(x,y)=>{})) {
    e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{Ratio=ratio,MaxContracts=30,Target=100},new RiskLatch())});Drain(e);
    l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",10));Drain(e);int owned=(int)Math.Floor(10*ratio);Fill(a,owned);Drain(e);
    int index=0;foreach(int quantity in new[]{1,3,6}) {
     string oco="fraction group "+index++;
     l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,oco,quantity,98));
     l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,oco,quantity,110));
    }
    Drain(e);for(int i=0;i<3;i++){e.Poll();Drain(e);}
    var active=a.Orders.Where(x=>x.OrderAction==NinjaTrader.Cbi.OrderAction.Sell&&!NinjaTrader.Cbi.Order.IsTerminalState(x.OrderState)).ToArray();
    int coverage=active.GroupBy(x=>x.Oco).Sum(g=>g.Max(x=>x.Quantity-x.Filled));
    Check(coverage==owned,"fractional plan must cover every owned integer lot exactly once across groups, ratio="+ratio+"; "+Probe(a));
    var groups=active.GroupBy(x=>x.Oco).ToArray();Check(groups.All(g=>g.Count()==2),"each nonzero allocation retains both explicit OCO members");
   }
  }
 }
 static void UnequalTargetDoesNotRetireSoleStop() {
  var l=Acc("unequal leader");var a=Acc("unequal follower");
  using(var e=Arm(l,a)) {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);Fill(a,4);Drain(e);
   var stop=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"unequal",4,98);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=98;l.Emit(stop);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"unequal",2,110));Drain(e);
   var target=a.Orders.Single(x=>x.OrderAction==NinjaTrader.Cbi.OrderAction.Sell&&x.LimitPrice==110);
   target.Filled=2;target.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(target);Drain(e);e.Poll();Drain(e);
   var protection=a.Orders.Single(x=>x.OrderType==NinjaTrader.Cbi.OrderType.StopMarket);
   Check(a.Cancels==0&&protection.OrderState==NinjaTrader.Cbi.OrderState.Working&&protection.Quantity==2,"terminal target is not group completion: keep sole stop for allocated remainder; "+Probe(a));
  }
 }
 static void PartialTerminalDoesNotCancelSoleProtection() {
  var l=Acc("partial terminal leader");var a=Acc("partial terminal follower");int locks=0;
  using(var e=Arm(l,a,null,(x,y)=>locks++)) {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"partial terminal",2,98));l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"partial terminal",2,110));Drain(e);
   var target=a.Orders.Single(x=>x.LimitPrice==110);target.Filled=1;target.OrderState=NinjaTrader.Cbi.OrderState.Filled;
   a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(target);Drain(e);e.Poll();Drain(e);
   var protection=a.Orders.Single(x=>x.LimitPrice==98);
   Check(locks==1&&a.Cancels==0&&protection.OrderState==NinjaTrader.Cbi.OrderState.Working,"ambiguous partial terminal freezes sole protection, never retires it; "+Probe(a));
   Check(ExitLink(e,target).ObservedFilled==1,"retain positive partial terminal evidence");
  }
 }
 static void GroupDoubleFillPermutationsRetainReversalEvidence() {
  foreach(bool reverse in new[]{false,true}) {
   var l=Acc("double group leader "+reverse);var a=Acc("double group follower "+reverse);int locks=0;
   using(var e=Arm(l,a,null,(x,y)=>locks++)) {
    l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);
    l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"double group",2,98));l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"double group",2,110));Drain(e);
    var exits=a.Orders.Where(x=>x.OrderAction==NinjaTrader.Cbi.OrderAction.Sell).ToArray();
    var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
    var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);worker.Post(()=>{entered.Set();release.WaitOne();});Check(entered.WaitOne(3000),"double-fill barrier");
    foreach(var exit in reverse?exits.Reverse():exits){exit.Filled=2;exit.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(exit);}
    a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Short});release.Set();Drain(e);e.Poll();Drain(e);
    Check(locks==1&&exits.Sum(x=>ExitLink(e,x).ObservedFilled)==4,"both callback permutations retain all reversal evidence");
    Check(a.Submits==3&&a.Cancels==0&&a.Flattens==0,"no speculative cancel, catch-up or reversal recovery");
   }
  }
 }
 static void SellOpenedShortHasGroupOwnership(){var l=Acc("short group lead");var a=Acc("short group follow");
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Drain(e);var entry=a.Orders.Single();
   entry.Filled=2;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Short});a.Emit(entry);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Short});
   var stop=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.BuyToCover,"short group",2,99);l.Emit(stop);Drain(e);
   Check(a.Submits==2,"Sell-opened short has its explicit group protection copied");
   var link=ExitLink(e,a.Orders.Last());Check(ClaimEntry(link)==entry&&link.Group.Quota==2,"group owns captured Sell short entry, not an invented long");
   Check(UnprotectedNow(e)==0,"short group accounts for both captured lots");}}
 static void LateGroupExitFillAfterConfirmedFlatLocks(){var l=Acc("late flat exit lead");var a=Acc("late flat exit follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Drain(e);Fill(a,2);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"late flat exit",2,99));Drain(e);var oldExit=a.Orders.Last();
   e.Flatten(new[]{a},inst,e.Mode);Drain(e);Thread.Sleep(3600);e.Poll();Drain(e);Check(latest!=null&&!latest.Locked,"Flat confirmed clean before late exit fill");
   oldExit.Filled=2;oldExit.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Short});a.Emit(oldExit);Drain(e);
   Check(latest.Locked&&!latest.Following,"late retired-group fill locks even when reversed Position agrees with executions");
   Check(ExitLink(e,oldExit).ObservedFilled==2&&a.Submits==2&&a.Flattens==1,"late fill retained with no automatic close/retry");}}
 static void ConfirmedFlatRetiresPriorGroupOwnership(){var l=Acc("flat group lead");var a=Acc("flat group follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Drain(e);Fill(a,2);Drain(e);var priorEntry=a.Orders[0];
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"flat prior",2,99));Drain(e);Check(a.Submits==2,"prior group copied");
   var priorGroup=ExitLink(e,a.Orders[1]).Group;
   e.Flatten(new[]{a},inst,e.Mode);Drain(e);Thread.Sleep(3600);e.Poll();Drain(e);e.Poll();Drain(e);
   Check(latest!=null&&!latest.Locked&&!latest.Following,"provider-confirmed Flat stays clean and OFF; reason: "+(latest==null?"":latest.Reason));
   e.SetFollowing(a.Name,true);Drain(e);Check(latest.Following&&!latest.Locked,"explicit refollow after confirmed Flat");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Drain(e);var nextEntry=a.Orders.Last();
   nextEntry.Filled=2;nextEntry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(nextEntry);Drain(e);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"flat next",2,98));Drain(e);
   Check(a.Submits==4,"new round has its explicit protection copied");
   var next=ExitLink(e,a.Orders.Last());Check(ClaimEntry(next)==nextEntry&&ClaimEntry(next)!=priorEntry,"new protection cannot reuse flattened entry lots");
   Check(ExitLink(e,priorEntry).ObservedFilled==2&&priorGroup.Members.Any(x=>x.Order==a.Orders[1]),"historical ownership evidence retained");
   Check(next.Group.Quota==2&&UnprotectedNow(e)==0&&!latest.Locked,"new group fully covers only the new round");}}
 static void OcoCompletedGroupDoesNotCancelOtherProtectedGroup(){
  var l=Acc("oco1 lead");var a=Acc("oco1 follow");AccountTelemetry t=null;
  using(var e=Arm(l,a,x=>t=x)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,4);Drain(e);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"oco1 A",2,99));l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"oco1 A",2,110));
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"oco1 B",2,98));l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"oco1 B",2,111));
   Wait(()=>a.Submits==5,"four protective orders submitted; "+Probe(a));Drain(e);
   var aTarget=a.Orders.Single(o=>o.LimitPrice==110);aTarget.Filled=2;aTarget.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(aTarget);Drain(e);e.Poll();Drain(e);
   var bStop=a.Orders.Single(o=>o.LimitPrice==98);var bTarget=a.Orders.Single(o=>o.LimitPrice==111);var aStop=a.Orders.Single(o=>o.LimitPrice==99);
   Check(aStop.OrderState==NinjaTrader.Cbi.OrderState.Cancelled,"A's sibling stop is retired; "+Probe(a));
   // Window 1: A's stop cancel is requested but NOT yet acknowledged. Captured evidence still shows it Working, so it still
   // reserves 2 and B appears to have no closable exposure. B's sole protection must be frozen, never cancelled.
   Check(bStop.OrderState==NinjaTrader.Cbi.OrderState.Working&&bTarget.OrderState==NinjaTrader.Cbi.OrderState.Working,"B group protection must stay working before A's cancel ack; "+Probe(a));
   Check(bStop.Quantity==2&&bTarget.Quantity==2,"B quantities frozen before the ack; "+Probe(a));
   // Window 2: the ack arrives. B keeps full protection of the remaining 2.
   a.Emit(aStop);Drain(e);e.Poll();Drain(e);
   Check(bStop.OrderState==NinjaTrader.Cbi.OrderState.Working&&bTarget.OrderState==NinjaTrader.Cbi.OrderState.Working&&bStop.Quantity==2&&bTarget.Quantity==2,"B group protection intact after A's cancel ack; "+Probe(a));
  }
 }
 // Supersedes the old manual-only policy assertion: explicit B intent and fixed claims now
 // authorize B's late protection. No native order is invented and no entry is rearmed.
 static void CertifiedLateEntryFillProtectsWaitingGroup() {
  foreach(bool queued in new[]{false,true})foreach(bool lateFirst in new[]{false,true}) {
   var l=Acc("late certified leader "+queued+lateFirst);var a=Acc("late certified follower "+queued+lateFirst);AccountTelemetry latest=null;
   using(var e=Arm(l,a,x=>latest=x)) {
    l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);Fill(a,2);Drain(e);
    foreach(double price in new[]{99.0,110.0})l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"late certified A",2,price));Drain(e);
    foreach(double price in new[]{98.0,111.0})l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"late certified B",2,price));Drain(e);
    Check(a.Submits==3,"B waits for its own entry ordinals");
    var target=a.Orders[2];var entry=a.Orders[0];
    var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
    var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);
    if(queued){worker.Post(()=>{entered.Set();release.WaitOne();});Check(entered.WaitOne(3000),"late callback barrier");}
    Action complete=()=>{target.Filled=2;target.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Emit(target);};
    Action late=()=>{entry.Filled=4;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(entry);};
    if(lateFirst){late();if(!queued)Drain(e);complete();}else{complete();if(!queued)Drain(e);late();}
    a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});release.Set();Drain(e);
    a.Emit(a.Orders[1]);Drain(e);for(int k=0;k<3;k++){e.Poll();Drain(e);}
    var b=a.Orders.Where(x=>x.LimitPrice==98||x.LimitPrice==111).ToArray();
    Check(a.Submits==5&&b.Length==2&&b.All(x=>x.Quantity==2&&x.OrderState==NinjaTrader.Cbi.OrderState.Working),"both explicit B exits cover its late allocated lots; "+Probe(a));
    Check(UnprotectedNow(e)==0,"late B plan has no integer coverage gap");
    Check(latest!=null&&!(latest.Reason??"").Contains("UNPROTECTED"),"accepted B coverage removes stale uncovered-count warning without rearming entries");
    Check(b.All(x=>ClaimEntry(ExitLink(e,x))==entry),"late fills preserve B's entry ownership");
    Check(a.Flattens==0&&a.Orders.Count(x=>x.OrderAction==NinjaTrader.Cbi.OrderAction.Buy)==1,"never invent a close or new entry");
   }
  }
 }
 // Issue #3 guard (review-driven): a leader-cancelled exit whose follower cancel is NOT acknowledged is still a working order and must keep
 // reserving capacity, whatever OCO id the NEW exit carries. Only a sibling the ENGINE retired because its OCO group completed is exempt.
 static int WorkingSell(NinjaTrader.Cbi.Account a){return Snap(a).Where(o=>o.OrderAction==NinjaTrader.Cbi.OrderAction.Sell&&!NinjaTrader.Cbi.Order.IsTerminalState(o.OrderState)).Sum(o=>o.Quantity-o.Filled);}
 static void LeaderCancelledUnackedExit(string xOco,string yOco,int held,bool partialFirst,int polls,string why){
  var l=Acc("ocg lead "+why);var a=Acc("ocg follow "+why);a.AsyncCancel=true;
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",held));Wait(()=>a.Submits==1,"entry "+why);Fill(a,held);Drain(e);
   var x=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,xOco,held,99);l.Emit(x);Wait(()=>a.Submits==2,"exit X "+why+"; "+Probe(a));Drain(e);
   int open=held;
   if(partialFirst){var fx=a.Orders[1];fx.Filled=1;fx.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=held-1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(fx);Drain(e);open=held-1;}
   x.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(x);Drain(e);   // leader cancels X; follower cancel is async and never acknowledged
   Check(WorkingSell(a)==open,"X must still be working and unacknowledged ("+why+"); open="+open+" "+Probe(a));
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,yOco,open,98));Drain(e);
   for(int k=0;k<polls;k++){e.Poll();Drain(e);}
   Check(a.Submits==2&&a.Cancels==1,"unacknowledged cancellation blocks replacement without repeated cancels ("+why+")");
   Check(WorkingSell(a)<=open,"working exit quantity must never exceed the "+open+" lots still held ("+why+"); working="+WorkingSell(a)+" "+Probe(a));
  }
 }
 static void SameOcoCancellationDoesNotCancelExistingSibling() {
  var l=Acc("same sibling leader");var a=Acc("same sibling follower");a.AsyncCancel=true;
  using(var e=Arm(l,a)) {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);
   var first=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"shared sibling",2,99);l.Emit(first);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"shared sibling",2,98));Drain(e);
   Check(a.Submits==3&&a.Orders[1].Oco==a.Orders[2].Oco,"ordinary active OCO siblings still share capacity");
   first.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(first);Drain(e);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"shared sibling",2,97));Drain(e);for(int i=0;i<3;i++){e.Poll();Drain(e);}
   Check(a.Submits==3&&a.Cancels==1&&a.Orders[2].Quantity==2&&a.Orders[2].OrderState==NinjaTrader.Cbi.OrderState.Working,"block new member without cancelling/resizing existing sole sibling");
  }
 }
 static void SameOcoCapturedCancelAckReleasesCapacityForExplicitNewExit() {
  var l=Acc("same ack leader");var a=Acc("same ack follower");a.AsyncCancel=true;
  using(var e=Arm(l,a)) {
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);
   var first=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"shared ack",2,99);l.Emit(first);Drain(e);var old=a.Orders[1];
   first.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(first);Drain(e);
   old.OrderState=NinjaTrader.Cbi.OrderState.Cancelled; // wrapper mutation alone is not an acknowledgement
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"shared ack",2,98));Drain(e);
   Check(a.Submits==2,"terminal wrapper without captured ACK still reserves capacity");
   a.Emit(old);Drain(e);Check(a.Submits==2,"terminal exit policy retires waiting request; never autonomous retry");
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"shared ack",2,97));Drain(e);
   Check(a.Submits==3&&a.Orders[2].Quantity==2&&WorkingSell(a)==2,"captured cancel ACK permits a fresh explicit leader exit");
  }
 }
 static void UnackedCancelledIndependentExitStillWaits(){LeaderCancelledUnackedExit("","",2,false,5,"independent no-OCO cancellation");}
 static void UnackedCancelledExitSameOcoStillReserves(){LeaderCancelledUnackedExit("same pending","same pending",2,false,1,"same-OCO");}
 static void UnackedCancelledExitSameOcoNeverAckedStillReserves(){LeaderCancelledUnackedExit("same forever","same forever",2,false,5,"same-OCO never-acked");}
 static void UnackedCancelledPartialExitSameOcoStillReserves(){LeaderCancelledUnackedExit("same partial","same partial",2,true,1,"same-OCO partial");}
 static void UnackedCancelledExitDifferentOcoStillReserves(){LeaderCancelledUnackedExit("","ocg B",2,false,1,"noOco-vs-B");LeaderCancelledUnackedExit("ocg A","ocg B",2,false,1,"A-vs-B");LeaderCancelledUnackedExit("ocg A2","",2,false,1,"A-vs-none");}
 static void UnackedCancelledExitNeverAckedStillReserves(){LeaderCancelledUnackedExit("ocg A3","ocg B3",2,false,5,"never-acked");}
 static void UnackedCancelledPartiallyFilledExitStillReserves(){LeaderCancelledUnackedExit("ocg A4","ocg B4",2,true,1,"partial");}
 // Issue #2 property sweep. Entry 4 at the leader. The follower entry has captured fill c when the leader bracket arrives and the follower
 // stop is acknowledged. Then the provider fills d MORE lots: that callback is either applied or still QUEUED, Position reads p, and the
 // leader amends the exit to s2. TRUE filled = c+d. INVARIANTS on every outbound Change and on the final state:
 //  (I1) no Change below the quantity already acknowledged while the Position view lags (stale evidence must not shrink protection);
 //  (I2) NON-terminal exit quantity never exceeds TRUE filled lots (reversal risk), at every observation point;
 //  (I3) once the callback is applied and Position agrees with truth, protection converges to min(s2, true filled).
 static string FrontierCase(int c,int d,int p,int s2,bool queued){
  string id=""+c+d+p+s2+(queued?"q":"n");
  var l=Acc("fr lead "+id);var a=Acc("fr follow "+id);
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry "+id);
   var entry=a.Orders[0];
   if(c>0){entry.Filled=c;entry.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=c,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);Drain(e);}
   var stopL=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"fr bracket",4,99);l.Emit(stopL);
   if(c>0){Wait(()=>a.Submits==2,"stop "+id);Drain(e);}else{Drain(e);}
   int acked=a.Orders.Count>1?a.Orders[1].Quantity:0;
   var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);
   if(queued){worker.Post(()=>{entered.Set();release.WaitOne();});entered.WaitOne(3000);}
   int trueFilled=c+d;
   if(d>0){entry.Filled=trueFilled;entry.OrderState=trueFilled>=4?NinjaTrader.Cbi.OrderState.Filled:NinjaTrader.Cbi.OrderState.PartFilled;a.Emit(entry);}
   a.Positions.Clear();if(p>0)a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=p,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   stopL.Quantity=s2;stopL.LimitPrice=98;l.Emit(stopL);
   var bad=new List<string>();
   Func<string,int> working=where=>{int w=Snap(a).Where(o=>o.OrderAction==NinjaTrader.Cbi.OrderAction.Sell&&!NinjaTrader.Cbi.Order.IsTerminalState(o.OrderState)).Sum(o=>o.Quantity-o.Filled);if(w>trueFilled)bad.Add("I2("+where+") working "+w+" > true filled "+trueFilled);return w;};
   working("before release");
   if(queued)release.Set();
   Drain(e);working("after drain");e.Poll();Drain(e);working("after poll");
   int[] sent;lock(a.ChangeQuantities)sent=a.ChangeQuantities.ToArray();
   if(acked>0&&sent.Any(q=>q<acked&&q<c&&p<trueFilled))bad.Add("I1 change "+string.Join(",",sent)+" below acknowledged "+acked+"/captured "+c+" while Position lags (p="+p+")");
   a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=trueFilled,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   if(trueFilled==0)a.Positions.Clear();
   e.Poll();Drain(e);e.Poll();Drain(e);
   int fin=working("final");
   int want=a.Orders.Count>1||trueFilled>0?Math.Min(s2,trueFilled):0;
   if(trueFilled>0&&a.Orders.Count>1&&fin!=want)bad.Add("I3 after catch-up working "+fin+" want "+want);
   Console.WriteLine("COMBO "+id+" acked="+acked+" changes=["+string.Join(",",sent)+"] final="+fin);
   return bad.Count==0?null:"c="+c+" d="+d+" p="+p+" s2="+s2+" queued="+queued+" => "+string.Join("; ",bad)+" "+Probe(a);
  }
 }
 static void FrontierPropertySweep(){
  var fails=new List<string>();int ran=0;
  foreach(int c in new[]{0,2})foreach(int d in new[]{0,1,2})foreach(int p in new[]{0,1,2,3,4})foreach(int s2 in new[]{1,2,4})foreach(bool q in new[]{false,true}){
   if(c+d>4||(d==0&&q))continue;
   ran++;string r=null;try{r=FrontierCase(c,d,p,s2,q);}catch(Exception ex){r="c="+c+" d="+d+" p="+p+" s2="+s2+" queued="+q+" EXC "+ex.Message;}
   if(r!=null)fails.Add(r);
  }
  Console.WriteLine("SWEEP combos="+ran+" failures="+fails.Count);foreach(var f in fails.Take(40))Console.WriteLine("SWEEPFAIL "+f);
  Check(ran>=100,"sweep must actually enumerate many combinations: "+ran);
  Check(fails.Count==0,"frontier property sweep: "+fails.Count+" violating combinations; first: "+(fails.Count>0?fails[0]:""));
 }
 // Issue #2: TWO independent (non-OCO) exits 2+2 on 4 held lots. The leader then AMENDS one of them upward (to 4) and the other too.
 // Total working exit quantity must never exceed the 4 lots held, for any Position reading, or the account can reverse.
 static void TwoExitsAmendedUpNeverOverCover(){
  foreach(int p in new[]{4,3,2,0}){
   var l=Acc("two up lead "+p);var a=Acc("two up follow "+p);
   using(var e=Arm(l,a)){
    l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,4);Drain(e);
    var x=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"",2,99);var y=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"",2,110);
    l.Emit(x);l.Emit(y);Wait(()=>a.Submits==3,"two exits; "+Probe(a));Drain(e);
    a.Positions.Clear();if(p>0)a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=p,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
    x.Quantity=4;x.LimitPrice=98;l.Emit(x);Drain(e);y.Quantity=4;y.LimitPrice=111;l.Emit(y);Drain(e);e.Poll();Drain(e);e.Poll();Drain(e);
    Check(WorkingSell(a)<=4,"total working exit quantity must never exceed the 4 lots held (position reads "+p+"); working="+WorkingSell(a)+" "+Probe(a));
   }
  }
 }
 // Issue #4: one stalled follower must not delay healthy ones. N followers; follower #1 blocks inside Submit. Healthy followers must be
 // submitted without waiting for the stalled one, at 10 / 20 / 30 accounts, and the stalled one must still receive its order afterwards.
 static void StalledFollowerDoesNotBlockHealthyOnes(){
  foreach(int n in new[]{10,20,30}){
   var l=Acc("hol lead "+n);var fs=new List<NinjaTrader.Cbi.Account>();
   for(int i=0;i<n;i++)fs.Add(Acc("hol f"+n+"_"+i));
   var stalled=fs[0];stalled.SubmitEntered=new ManualResetEvent(false);stalled.SubmitRelease=new ManualResetEvent(false);
   var rows=fs.Select(x=>Tuple.Create(x,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())).ToArray();
   var e=new CopierEngine(s=>{},t=>{},(att,s)=>{},(nm,r)=>{});
   try{
    e.Start(l,inst,rows);Wait(()=>e.EntriesArmed,"arm "+n);
    l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));
    Check(stalled.SubmitEntered.WaitOne(3000),"stalled follower reached Submit ("+n+")");
    var sw=System.Diagnostics.Stopwatch.StartNew();
    bool healthyDone=false;
    while(sw.ElapsedMilliseconds<1500){if(fs.Skip(1).All(x=>x.Submits==1)){healthyDone=true;break;}Thread.Sleep(10);}
    int done=fs.Skip(1).Count(x=>x.Submits==1);
    Check(healthyDone,"while ONE follower is stalled inside Submit, the other "+(n-1)+" must still be served within 1.5s; served "+done+"/"+(n-1)+" ("+sw.ElapsedMilliseconds+"ms)");
    stalled.SubmitRelease.Set();
    Wait(()=>stalled.Submits==1,"the stalled follower still receives its order once released ("+n+")");
   }finally{stalled.SubmitRelease.Set();e.Dispose();}
  }
 }
 // Issue #4 hazards of per-account dispatch. Every one of these must hold with a stalled provider call in flight.
 static CopierEngine ArmMany(NinjaTrader.Cbi.Account l,List<NinjaTrader.Cbi.Account> fs,Action<string,string> persist=null){
  var rows=fs.Select(x=>Tuple.Create(x,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())).ToArray();
  var e=new CopierEngine(s=>{},t=>{},(att,s)=>{},persist??((nm,r)=>{}));e.Start(l,inst,rows);Wait(()=>e.EntriesArmed,"arm many");return e;
 }
 // (a) the engine must refuse to close while a provider call is still unresolved, then close cleanly once it returns.
 static void StalledProviderCallBlocksCloseUntilResolved(){
  var l=Acc("hol close lead");var a=Acc("hol close a");var b=Acc("hol close b");
  a.SubmitEntered=new ManualResetEvent(false);a.SubmitRelease=new ManualResetEvent(false);
  var e=ArmMany(l,new List<NinjaTrader.Cbi.Account>{a,b});
  try{
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Check(a.SubmitEntered.WaitOne(3000),"a stalled");Wait(()=>b.Submits==1,"b served");
   Check(!e.CanClose(),"CanClose must be false while a provider call is in flight");
   e.Dispose();Check(e.Attached,"Dispose must refuse while a provider call is unresolved (still attached)");
   a.SubmitRelease.Set();Wait(()=>a.Submits==1,"a released");Drain(e);
   Check(e.ProviderCallsInFlight==0,"no provider call left in flight; "+e.ProviderCallsInFlight);
  }finally{a.SubmitRelease.Set();}
 }
 // (b) a Submit that THROWS on one follower locks only that follower; healthy followers are untouched and still served.
 static void ThrowingFollowerLocksOnlyItself(){
  var l=Acc("hol throw lead");var fs=Enumerable.Range(0,10).Select(i=>Acc("hol throw f"+i)).ToList();fs[3].ThrowSubmit=true;
  var locked=new List<string>();var e=ArmMany(l,fs,(n,r)=>{lock(locked)locked.Add(n);});
  try{
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Wait(()=>fs.Where((x,i)=>i!=3).All(x=>x.Submits==1),"healthy served");Drain(e);
   Check(fs[3].Submits==0,"throwing follower sent nothing");
   string[] lk;lock(locked)lk=locked.ToArray();
   Check(lk.Length==1&&lk[0]==fs[3].Name,"exactly the throwing follower is locked; locked=["+string.Join(",",lk)+"]");
  }finally{e.Dispose();}
 }
 // (c) per-account ORDER is preserved: Submit then Change then Cancel for ONE follower reach the provider in that order.
 static void PerAccountCommandOrderIsPreserved(){
  var l=Acc("hol order lead");var a=Acc("hol order a");var log=new List<string>();
  var e=ArmMany(l,new List<NinjaTrader.Cbi.Account>{a});
  try{
   var x=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Buy,"",4,95);l.Emit(x);Wait(()=>a.Submits==1,"submit");Drain(e);
   x.LimitPrice=94;l.Emit(x);Drain(e);x.LimitPrice=93;l.Emit(x);Drain(e);
   x.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(x);Drain(e);
   Check(a.Changes>=1&&a.Cancels==1,"changes then cancel arrived; changes="+a.Changes+" cancels="+a.Cancels);
   Check(a.Orders[0].LimitPrice==93,"the LAST price (93) won, not a reordered earlier one; price="+a.Orders[0].LimitPrice);
   Check(a.Orders[0].OrderState==NinjaTrader.Cbi.OrderState.Cancelled,"cancel applied last; "+a.Orders[0].OrderState);
  }finally{e.Dispose();}
 }
 // (d) a cancel for a follower whose provider is stalled does not block cancelling the others (OFF on many accounts).
 static void StalledFollowerDoesNotBlockCancelOfOthers(){
  var l=Acc("hol cancel lead");var fs=Enumerable.Range(0,10).Select(i=>Acc("hol cancel f"+i)).ToList();
  var e=ArmMany(l,fs);
  try{
   var x=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Buy,"",2,95);l.Emit(x);Wait(()=>fs.All(y=>y.Submits==1),"all submitted");Drain(e);
   var lead=fs[0];lead.CancelEntered=new ManualResetEvent(false);lead.CancelRelease=new ManualResetEvent(false);
   x.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(x);
   Check(lead.CancelEntered.WaitOne(3000),"first follower's cancel is stalled inside the provider");
   var sw=System.Diagnostics.Stopwatch.StartNew();bool ok=false;while(sw.ElapsedMilliseconds<1500){if(fs.Skip(1).All(y=>y.Cancels==1)){ok=true;break;}Thread.Sleep(10);}
   Check(ok,"the other 9 cancels must go through while one is stalled; done "+fs.Skip(1).Count(y=>y.Cancels==1)+"/9");
   lead.CancelRelease.Set();Wait(()=>lead.Cancels==1,"stalled cancel completes");
  }finally{fs[0].CancelRelease?.Set();e.Dispose();}
 }
 // (a2) A stalled CANCEL has no ledger flag of its own: only the in-flight provider-call count keeps a close from detaching under it.
 static void StalledCancelBlocksCloseUntilResolved(){
  var l=Acc("hol cclose lead");var a=Acc("hol cclose a");
  var e=ArmMany(l,new List<NinjaTrader.Cbi.Account>{a});
  try{
   var x=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Buy,"",2,95);l.Emit(x);Wait(()=>a.Submits==1,"submitted");Drain(e);
   // the entry is cancelled by the provider-visible path, but its terminal ack arrives so nothing else keeps the ledger open:
   a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(a.Orders[0]);Drain(e);
   // now a second leader order whose cancel stalls
   var y=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Buy,"",2,94);l.Emit(y);Wait(()=>a.Submits==2,"second submitted");Drain(e);
   a.CancelEntered=new ManualResetEvent(false);a.CancelRelease=new ManualResetEvent(false);
   y.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(y);Check(a.CancelEntered.WaitOne(3000),"cancel stalled inside provider");
   // make every OTHER ledger condition clean so ONLY the in-flight call can block the close
   a.Orders[1].OrderState=NinjaTrader.Cbi.OrderState.Cancelled;
   Check(e.ProviderCallsInFlight==1,"one provider call in flight; "+e.ProviderCallsInFlight);
   // Isolate the in-flight counter: clear the engine's separate ledger flag by reflection, as it would be once evidence settles.
   typeof(CopierEngine).GetField("ledgerUnresolved",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).SetValue(e,false);
   Check(!e.CanClose(),"with every other condition clean, ONLY the unresolved provider call may keep CanClose false");
   a.CancelRelease.Set();Drain(e);Check(e.ProviderCallsInFlight==0,"in flight returns to 0; "+e.ProviderCallsInFlight);
   Check(e.CanClose(),"CanClose becomes true once the provider call returns and evidence is clean");
  }finally{a.CancelRelease?.Set();}
 }
 // (c2) ordering under pressure: many price changes in a row for ONE follower must reach the provider strictly in order.
 static void PerAccountOrderUnderBurst(){
  var l=Acc("hol burst lead");var a=Acc("hol burst a");
  var e=ArmMany(l,new List<NinjaTrader.Cbi.Account>{a});
  try{
   var x=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Buy,"",2,100);l.Emit(x);Wait(()=>a.Submits==1,"submit");Drain(e);
   for(int p=99;p>=60;p--){x.LimitPrice=p;l.Emit(x);}
   Drain(e);
   Check(a.Orders[0].LimitPrice==60,"final price must be the LAST one sent (60), a reordered earlier command must never win; got "+a.Orders[0].LimitPrice);
   int[] seen;lock(a.ChangePrices)seen=a.ChangePrices.ToArray();
   for(int i=1;i<seen.Length;i++)Check(seen[i]<seen[i-1],"provider saw prices out of order at "+i+": ["+string.Join(",",seen)+"]");
  }finally{e.Dispose();}
 }
 // Issue #4 review counterexamples (independent reviewer, reproduced here). Commands now reach the provider LATER than the engine decided them,
 // so every decision that used to read "already applied" state must account for queued commands.
 // R1: a Flatten must not overtake a Submit already queued/in flight for the same account.
 static void FlattenDoesNotOvertakeQueuedSubmit(){
  var l=Acc("hol r1 lead");var a=Acc("hol r1 a");
  var e=ArmMany(l,new List<NinjaTrader.Cbi.Account>{a});
  try{
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);
   a.SubmitEntered=new ManualResetEvent(false);a.SubmitRelease=new ManualResetEvent(false);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"",2,90));Check(a.SubmitEntered.WaitOne(3000),"exit submit is in flight inside the provider");
   e.Flatten(new[]{a},inst,e.Mode);Thread.Sleep(150);
   Check(a.Flattens==0,"Flatten must wait behind the in-flight Submit for the SAME account; flattens="+a.Flattens);
   a.SubmitRelease.Set();Wait(()=>a.Flattens==1,"flatten reaches provider after the submit");Drain(e);
   Check(WorkingSell(a)==0,"a flat account must not end with a working Sell; "+Probe(a));
  }finally{a.SubmitRelease.Set();e.Dispose();}
 }
 // R2: after one provider call for an account throws, a later ENTRY for that account must not be sent, even if it was decided before
 // the failure completion reached the engine thread.
 static void SubmitThrowStillSendsNoSecondEntry(){
  var l=Acc("hol r2 lead");var a=Acc("hol r2 a");a.ThrowSubmit=true;
  a.SubmitEntered=new ManualResetEvent(false);a.SubmitRelease=new ManualResetEvent(false);
  var e=ArmMany(l,new List<NinjaTrader.Cbi.Account>{a});
  try{
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Check(a.SubmitEntered.WaitOne(3000),"first submit in flight");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Thread.Sleep(200);   // engine thread is free: second entry decided while first is unresolved
   a.SubmitRelease.Set();Drain(e);Thread.Sleep(100);Drain(e);
   Check(a.SubmitAttempts==1,"after the first Submit threw, no further entry may be attempted on that account; attempts="+a.SubmitAttempts);
  }finally{a.SubmitRelease.Set();e.Dispose();}
 }
 // R3: a Change still queued (stalled) must not make a later REVERT look like "no change".
 static void RevertAfterQueuedChangeIsStillSent(){
  var l=Acc("hol r3 lead");var a=Acc("hol r3 a");
  var e=ArmMany(l,new List<NinjaTrader.Cbi.Account>{a});
  try{
   var x=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Buy,"",2,95);l.Emit(x);Wait(()=>a.Submits==1,"submit");Drain(e);
   a.ChangeEntered=new ManualResetEvent(false);a.ChangeRelease=new ManualResetEvent(false);
   x.LimitPrice=99;l.Emit(x);Check(a.ChangeEntered.WaitOne(3000),"change to 99 stalled inside provider");
   x.LimitPrice=95;l.Emit(x);Thread.Sleep(200);
   a.ChangeRelease.Set();Wait(()=>a.Changes>=2||a.Orders[0].LimitPrice==95,"changes applied");Drain(e);
   Check(a.Orders[0].LimitPrice==95,"follower must track the leader's LAST price 95; got "+a.Orders[0].LimitPrice+" changes="+a.Changes);
  }finally{a.ChangeRelease?.Set();e.Dispose();}
 }
 // Issue #4 (self-inflicted regression found while fixing the review findings): once the follower exit has been amended and nothing else
 // changes, repeated polls must NOT keep sending Change commands. The inline engine sent 2; a stale "already sent" comparison made the new
 // dispatcher oscillate between two quantities forever (about 600 Change calls, 47 s). This is the exact sweep combination that exposed it:
 // captured fill 2, a further 2 lots filled, Position reading 3, leader amends the exit to 2.
 static void AmendedExitDoesNotOscillateOnPoll(){
  var l=Acc("hol osc lead");var a=Acc("hol osc a");
  var e=ArmMany(l,new List<NinjaTrader.Cbi.Account>{a});
  try{
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");
   var entry=a.Orders[0];entry.Filled=2;entry.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);Drain(e);
   var st=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"hol osc bracket",4,99);l.Emit(st);Wait(()=>a.Submits==2,"stop");Drain(e);
   entry.Filled=4;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(entry);
   a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=3,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   st.Quantity=2;st.LimitPrice=98;l.Emit(st);Drain(e);
   var sw=System.Diagnostics.Stopwatch.StartNew();
   for(int i=0;i<20;i++){e.Poll();Drain(e);}
   int sent;lock(a.ChangeQuantities)sent=a.ChangeQuantities.Count;
   Check(sent<=4,"20 polls with nothing changing must not cause a stream of Change commands; sent="+sent+" in "+sw.ElapsedMilliseconds+"ms");
  }finally{e.Dispose();}
 }
 // Issue #3 policy: the unprotected-lots text is computed from owned exposure minus working exit quantity, and is never optimistic.
 static void UnprotectedLotsTextIsExactAndNeverOptimistic(){
  var l=Acc("unprot lead");var a=Acc("unprot a");AccountTelemetry latest=null;
  var e=new CopierEngine(s=>{},t=>latest=t,(att,s)=>{},(n,r)=>{});
  try{
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"unprot A",2,99));l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"unprot A",2,110));
   Wait(()=>a.Submits==3,"A protected");Drain(e);
   var aT=a.Orders[2];aT.Filled=2;aT.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Emit(aT);Drain(e);
   var entry=a.Orders[0];entry.Filled=4;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);Drain(e);
   a.Emit(a.Orders[1]);Drain(e);e.Poll();Drain(e);
   Check(latest.Locked,"locked");
   var r=latest.Reason;
   Check(System.Text.RegularExpressions.Regex.IsMatch(r,@"2 lots? UNPROTECTED"),"exact count text '2 lots UNPROTECTED' expected; was: "+r);
   Check(r.IndexOf("coverage not established",StringComparison.OrdinalIgnoreCase)>=0,"must still say coverage is not established: "+r);
   Check(r.IndexOf("OK",StringComparison.Ordinal)<0&&r.IndexOf("protected by",StringComparison.OrdinalIgnoreCase)<0,"must never claim protection exists: "+r);
  }finally{e.Dispose();}
 }
 // The unprotected-lots figure itself: exact, never optimistic (a cancelled or terminal exit covers nothing), never a false alarm.
 static int UnprotectedNow(CopierEngine e){
  var fl=(System.Collections.IEnumerable)typeof(CopierEngine).GetField("followerView",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);object f=null;foreach(var x in fl){f=x;break;}
  var m=typeof(CopierEngine).GetMethod("UnprotectedLots",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);
  var box=new int[1];var done=new ManualResetEvent(false);var w=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
  w.Post(()=>{box[0]=(int)m.Invoke(e,new[]{f});done.Set();});Check(done.WaitOne(3000),"engine thread");return box[0];
 }
 static void UnprotectedLotsFigureIsExact(){
  var l=Acc("upf lead");var a=Acc("upf a");
  var e=ArmMany(l,new List<NinjaTrader.Cbi.Account>{a});
  try{
   Check(UnprotectedNow(e)==0,"no exposure: nothing unprotected; got "+UnprotectedNow(e));
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,4);Drain(e);
   Check(UnprotectedNow(e)==4,"4 lots held, no exit at all: 4 unprotected; got "+UnprotectedNow(e));
   var x=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"",2,99);l.Emit(x);Wait(()=>a.Submits==2,"exit 2");Drain(e);
   Check(UnprotectedNow(e)==2,"4 held, a 2-lot exit working: 2 unprotected (partial cover); got "+UnprotectedNow(e));
   var y=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"",2,110);l.Emit(y);Wait(()=>a.Submits==3,"exit 2b");Drain(e);
   Check(UnprotectedNow(e)==0,"two independent 2-lot exits cover 4: 0 unprotected (no false alarm); got "+UnprotectedNow(e));
   a.AsyncCancel=true;x.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(x);Drain(e);
   Check(UnprotectedNow(e)==2,"a cancelled exit covers NOTHING even while the provider still shows it working: 2 unprotected; got "+UnprotectedNow(e));
  }finally{e.Dispose();}
 }
 // F01 (Issue #2), scenario A: leader stop total 4; follower owned fill 2, wrapper already shows 4, Position reads 1.
 // Safety invariant: NO outbound Change may ever request a total below the 4 the stop was acknowledged at.
 static void F01PositionBehindOwnedNeverShrinksProtection(){
  var l=Acc("f01a lead");var a=Acc("f01a follow");int locks=0;
  using(var e=Arm(l,a,null,(n,r)=>locks++)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");
   Fill(a,4);Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"f01a bracket",4));Wait(()=>a.Submits==2,"stop submitted");Drain(e);
   var stop=a.Orders[1];Check(stop.Quantity==4,"stop acknowledged at 4");
   a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   e.Poll();Drain(e);e.Poll();Drain(e);
   int[] sent;lock(a.ChangeQuantities)sent=a.ChangeQuantities.ToArray();
   Check(sent.All(q=>q>=4),"every outbound Change must keep total>=4 while owned fills are 4; sent: ["+string.Join(",",sent)+"]");
   Check(stop.Quantity>=4,"working stop must never be shrunk below 4; is "+stop.Quantity);
  }
 }
 // scenario B: queued Working0 then PartFilled2 must not make an intermediate request smaller than captured fill 2 (and never re-expand later).
 static void F01QueuedStaleWorkingNeverUndersizes(){
  var l=Acc("f01b lead");var a=Acc("f01b follow");
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");
   Fill(a,2);Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"f01b bracket",4));Wait(()=>a.Submits==2,"stop");Drain(e);
   var entry=a.Orders[0];var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);worker.Post(()=>{entered.Set();release.WaitOne();});Check(entered.WaitOne(3000),"queue barrier");
   // older Working(fill 0) is queued first, then the real PartFilled(2); Position already reads 2 while the engine has not applied either yet
   entry.Filled=0;entry.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(entry);
   entry.Filled=2;entry.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Emit(entry);
   release.Set();Drain(e);e.Poll();Drain(e);
   int[] sent;lock(a.ChangeQuantities)sent=a.ChangeQuantities.ToArray();
   Check(sent.All(q=>q>=2),"no outbound Change may request a total below captured fill 2; sent: ["+string.Join(",",sent)+"]");
  }
 }
 static void ImmutableLateFillSafety(){var l=Acc("mutable fill lead");var a=Acc("mutable fill follow");int locks=0;using(var e=Arm(l,a,null,(n,r)=>locks++)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"completed",2));Wait(()=>a.Submits==2,"exit");Drain(e);var entry=a.Orders[0];var stop=a.Orders[1];var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);worker.Post(()=>{entered.Set();release.WaitOne();});Check(entered.WaitOne(3000),"queue barrier");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));stop.Filled=2;stop.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Emit(stop);entry.Filled=4;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);release.Set();Drain(e);e.Poll();Drain(e);Check(locks==1,"immutable callback ledger detects uncovered late fill");}}
 static void OffDelayedExitSafety(){var l=Acc("off delayed lead");var a=Acc("off delayed follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");Fill(a,2,false);Drain(e);e.SetFollowing(a.Name,false);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"lag protection"));Drain(e);a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});e.Poll();Drain(e);Check(a.Submits==2,"OFF retains delayed protection for observed owned fills");}}
 static void FlatLagProtectionSafety(){var l=Acc("flat lag lead");var a=Acc("flat lag follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"protect"));Wait(()=>a.Submits==2,"stop");Drain(e);a.Positions.Clear();e.Poll();Drain(e);Check(a.Orders[1].OrderState==NinjaTrader.Cbi.OrderState.Working,"ambiguous flat preserves sole protection");a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});e.Poll();Drain(e);Check(a.Submits==2&&a.Orders[1].OrderState==NinjaTrader.Cbi.OrderState.Working,"protection still working when Position catches up");}}
 static void OcoDivergenceSafety(){var l=Acc("oco race lead");var a=Acc("oco race follow");int locks=0;AccountTelemetry latest=null;using(var e=Arm(l,a,t=>latest=t,(n,r)=>locks++)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"same oco"));l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"same oco"));Drain(e);Check(a.Submits==3,"two OCO exits");a.Orders[1].Filled=2;a.Orders[1].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Orders[2].Filled=2;a.Orders[2].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions[0].MarketPosition=NinjaTrader.Cbi.MarketPosition.Short;a.Emit(a.Orders[1]);a.Emit(a.Orders[2]);Drain(e);e.Poll();Drain(e);Check(locks==1&&latest.Position==-2&&latest.Locked,"provider OCO double fill durably locked for manual recovery");}}
 static void ReplacementIdentitySafety(){var l=Acc("replacement lead");var a=Acc("replacement follow");using(var e=Arm(l,a)){var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);o.OrderId="provider-order-17";l.Emit(o);Wait(()=>a.Submits==1,"first entry");var replacement=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);replacement.Name=o.Name;replacement.OrderId=o.OrderId;replacement.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(replacement);Drain(e);Check(a.Submits==1,"provider ID replacement cannot duplicate copied entry");}}
 static void PersistenceFailureSafety(){var l=Acc("durable failure lead");var a=Acc("durable failure follow");using(var e=Arm(l,a,null,(n,r)=>{throw new System.IO.IOException("synthetic journal write failed");})){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"working entry");Drain(e);var manual=LeaderOrder(a,NinjaTrader.Cbi.OrderAction.Buy);a.Emit(manual);Drain(e);Check(a.Cancels==1&&a.Orders[0].OrderState==NinjaTrader.Cbi.OrderState.Cancelled,"persistence failure must not interrupt owned entry cancellation");}}
 static void TypeTransitionSafety(){var l=Acc("type change lead");var a=Acc("type change follow");using(var e=Arm(l,a)){var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);o.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;o.LimitPrice=0;o.StopPrice=100;l.Emit(o);Wait(()=>a.Submits==1,"stop market entry");o.OrderType=NinjaTrader.Cbi.OrderType.Limit;o.StopPrice=0;o.LimitPrice=95;o.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(o);Drain(e);Check(a.Changes==0&&a.Orders[0].StopPrice==100,"type transition rejected without corrupting submitted stop");}}
 static void AsyncCancelAckSafety(){var l=Acc("async off lead");var a=Acc("async off follow");AccountTelemetry latest=null;using(var e=Arm(l,a,t=>latest=t)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");a.AsyncCancel=true;e.SetFollowing(a.Name,false);Drain(e);Check(latest.DisablePending,"cancel pending");a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(a.Orders[0]);Drain(e);e.Poll();Drain(e);Check(!latest.DisablePending,"pending clears after terminal cancel acknowledgement");e.SetFollowing(a.Name,true);Drain(e);Check(latest.Following,"clean terminal ack permits explicit refollow");}}
 static void CancelledBracketSafety(){var l=Acc("cancel waiting lead");var a=Acc("cancel waiting follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"first",2));Wait(()=>a.Submits==2,"first exit");var waiting=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"independent stale",4);l.Emit(waiting);Drain(e);Check(a.Submits==2,"second waits reserved budget");waiting.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(waiting);Drain(e);a.Orders[1].OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(a.Orders[1]);Drain(e);Check(a.Submits==2,"cancelled protection retires stale waiting bracket");}}
 static void ManualTerminalPollSafety(){var l=Acc("manual filled lead");var a=Acc("manual filled follow");int locks=0;AccountTelemetry latest=null;using(var e=Arm(l,a,t=>latest=t,(n,r)=>locks++)){var manual=LeaderOrder(a,NinjaTrader.Cbi.OrderAction.Buy);manual.Filled=2;manual.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Orders.Add(manual);a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});e.Poll();Drain(e);Check(locks==1&&!latest.Following&&latest.Locked,"Poll detects terminal manual fills and unknown position");}}
 static void AsyncFlattenSafety(){var l=Acc("async flatten lead");var a=Acc("async flatten follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);a.NoopFlatten=true;e.Flatten(new[]{a},inst,e.Mode);Drain(e);e.Poll();Drain(e);Check(a.Submits==1,"unconfirmed flatten blocks concurrent new exits");var recover=typeof(CopierEngine).GetMethod("AcknowledgeFlattenAbandoned");Check(recover!=null,"explicit manual flatten recovery API required");recover.Invoke(e,new object[]{a.Name});Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"new stop"));Drain(e);Check(a.Flattens==1&&a.Submits==2&&a.Positions[0].Quantity==2,"unconfirmed flatten with no working close permits explicit mirrored recovery exit");}}
 static void InFlightOffSafety(){var l=Acc("linear lead");var a=Acc("linear follow");AccountTelemetry latest=null;a.SubmitEntered=new ManualResetEvent(false);a.SubmitRelease=new ManualResetEvent(false);using(var e=Arm(l,a,t=>latest=t)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Check(a.SubmitEntered.WaitOne(3000),"broker submit barrier");try{var dict=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);Check(dict.Values.Single().Single().SubmissionInFlight,"authorization marked in-flight before broker call");int generation=e.SetFollowing(a.Name,false);Check(latest.ProcessedFollowGeneration<generation,"OFF not processed while prior submit in flight");}finally{a.SubmitRelease.Set();}Drain(e);Drain(e);Check(a.Submits==1&&a.Cancels==1&&!latest.DisablePending,"prior authorized submit canceled then terminal ack observed");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Check(a.Submits==1,"zero newly authorized entry after OFF gate");}}
 static void FollowerReplacementSafety(){var l=Acc("f replace lead");var a=Acc("f replace follow");int locks=0;using(var e=Arm(l,a,null,(n,r)=>locks++)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");var entry=a.Orders[0];entry.OrderId="entry-9";a.Emit(entry);Drain(e);var replacement=a.CreateOrder(inst,entry.OrderAction,entry.OrderType,entry.OrderEntry,entry.TimeInForce,entry.Quantity,entry.LimitPrice,entry.StopPrice,entry.Oco,entry.Name,entry.Gtd,null);replacement.OrderId=entry.OrderId;replacement.Filled=2;replacement.OrderState=NinjaTrader.Cbi.OrderState.Filled;lock(a.Orders){a.Orders.Clear();a.Orders.Add(replacement);}a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(replacement);Drain(e);Check(locks==0,"stable follower provider ID recognizes replacement");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"replace exit"));Drain(e);Check(a.Submits==2&&a.Orders[1].Quantity==2,"replacement fill counted once and protects owned exposure");}}
 static void FillEvidenceNeverReadsFutureMutation(){var l=Acc("read ledger lead");var a=Acc("read ledger follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);var dict=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var link=dict.Values.Single().Single();a.Orders[0].Filled=4;var owned=typeof(CopierEngine).GetMethod("OwnedPosition",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);Check((int)owned.Invoke(e,new object[]{link.Follower})==2,"future mutable Filled cannot advance execution ledger");Check(link.ObservedFilled==2,"late fill evidence not consumed early");}}
 // Real NT 2026-10-15 (Tradeify leader via Chart Trader): Tradovate raises the leader order first with a client id (state Initialized),
 // then replaces it ONCE by the exchange id (Submitted/Accepted/Working/Filled). That was read as an ambiguous identity and locked every follower.
 // One pre-submit replacement is the same order; a second change, or a change from an already-submitted id, still fails closed.
 static void LeaderPreSubmitIdReplacementIsTheSameOrder(){var l=Acc("presub lead");var a=Acc("presub follow");int locks=0;using(var e=Arm(l,a,null,(n,r)=>locks++)){
  var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);o.OrderType=NinjaTrader.Cbi.OrderType.Market;o.LimitPrice=0;
  o.OrderId="ee7d2b59b1ed40b99fc4ba0c531fd71d";o.OrderState=NinjaTrader.Cbi.OrderState.Initialized;l.Emit(o);Drain(e);
  o.OrderId="699666570414";foreach(var st in new[]{NinjaTrader.Cbi.OrderState.Submitted,NinjaTrader.Cbi.OrderState.Accepted,NinjaTrader.Cbi.OrderState.Working}){o.OrderState=st;l.Emit(o);Drain(e);}
  Check(locks==0,"client id -> exchange id once is the same order; locks="+locks);Check(a.Submits==1,"copied exactly once; submits="+a.Submits);
  o.OrderId="699666579999";l.Emit(o);Drain(e);Check(locks>=1,"a second id change is still ambiguous and locks");}
  var l2=Acc("presub lead2");var a2=Acc("presub follow2");int locks2=0;using(var e=Arm(l2,a2,null,(n,r)=>locks2++)){
  var o=LeaderOrder(l2,NinjaTrader.Cbi.OrderAction.Buy,"",1);o.OrderId="699666570001";o.OrderState=NinjaTrader.Cbi.OrderState.Submitted;l2.Emit(o);Drain(e);
  o.OrderId="699666570002";o.OrderState=NinjaTrader.Cbi.OrderState.Working;l2.Emit(o);Drain(e);Check(locks2>=1,"an id change after submission still locks");}
 }
 static void BlankProviderTransitionSafety(){var l=Acc("id transition lead");var a=Acc("id transition follow");int locks=0;using(var e=Arm(l,a,null,(n,r)=>locks++)){var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(o);Drain(e);o.OrderId="late-provider-id";l.Emit(o);Drain(e);var replacement=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);replacement.OrderId=o.OrderId;replacement.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(replacement);Drain(e);Check(a.Submits==1&&locks==0,"blank to stable ID preserves same canonical identity");replacement.OrderId="";l.Emit(replacement);Drain(e);Check(a.Submits==1&&locks==1,"stable ID disappearance fails closed");}}
 static void NoCatchupReplacementSafety(){var l=Acc("no catchup lead");var a=Acc("no catchup follow");using(var e=Arm(l,a)){e.SetFollowing(a.Name,false);Drain(e);var old=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);old.OrderId="ignored-id";l.Emit(old);Drain(e);e.SetFollowing(a.Name,true);Drain(e);var replacement=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);replacement.OrderId=old.OrderId;replacement.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(replacement);Drain(e);Check(a.Submits==0,"replacement wrapper cannot bypass ignored canonical ID");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Check(a.Submits==1,"fresh explicit entry only");}}
 static void WorkingFlattenBlocksRecovery(){var l=Acc("flatten working lead");var a=Acc("flatten working follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);a.NoopFlatten=true;e.Flatten(new[]{a},inst,e.Mode);Drain(e);var brokerClose=LeaderOrder(a,NinjaTrader.Cbi.OrderAction.Sell,"",2);a.Orders.Add(brokerClose);a.Emit(brokerClose);Drain(e);e.AcknowledgeFlattenAbandoned(a.Name);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"no extra exit"));Drain(e);Check(a.Submits==1,"working external flatten prohibits recovery exit alongside it");}}
 static void ExecutionEvidenceRetained(){var l=Acc("evidence lead");var a=Acc("evidence follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2,false);Drain(e);var dict=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var link=dict.Values.Single().Single();var field=typeof(CopyLink).GetField("ExecutionEvidence");Check(field!=null,"retain immutable callback execution evidence");var evidence=(List<FollowerSnapshot>)field.GetValue(link);Check(evidence.Last().Filled==2,"fill evidence recorded");a.Orders[0].Filled=7;Check(evidence.Last().Filled==2,"stored evidence immutable after adapter mutation");}}
 static void ConfirmedCycleCanClose(){var l=Acc("clean cycle lead");var a=Acc("clean cycle follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"clean close"));Drain(e);var close=a.Orders[1];close.Filled=2;close.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Emit(close);Drain(e);Drain(e);Check(e.CanClose(),"matched immutable owned entry and exit executions plus no orders confirm cycle flat");e.StopFlat();Drain(e);Check(!e.Attached,"confirmed flat ledger permits detach");}}

 // Real NinjaTrader (Tradovate-backed accounts, trace 2026-10-12): the SAME Order object first reports Initialized with a client-side GUID,
 // then Submitted with the exchange id, which stays stable through Accepted / Working / Filled. That one replacement must not lock the follower.
 static void ClientIdReplacedByExchangeIdDoesNotLock(){var l=Acc("client id lead");var a=Acc("client id follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);var order=a.Orders[0];
  order.OrderId="2a31a2d89db7447089d8ad11829022a0";a.EmitCaptured(order,2,0,NinjaTrader.Cbi.OrderState.Initialized);Drain(e);
  order.OrderId="695407360007";a.EmitCaptured(order,2,0,NinjaTrader.Cbi.OrderState.Submitted);Drain(e);a.EmitCaptured(order,2,0,NinjaTrader.Cbi.OrderState.Accepted);Drain(e);a.EmitCaptured(order,2,0,NinjaTrader.Cbi.OrderState.Working);Drain(e);
  order.Filled=2;order.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.EmitCaptured(order,2,2,NinjaTrader.Cbi.OrderState.Filled);Drain(e);
  var dict=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var link=dict.Values.Single().Single();
  Check(!link.Follower.Latch.Locked,"client GUID replaced once by exchange id on the same wrapper must not lock");Check(link.ObservedFilled==2,"fill evidence kept");Check(link.ProviderId=="695407360007","provider identity is the exchange id, not the pre-submit GUID");}}
 // The conservative lock stays: once an exchange id is bound, a DIFFERENT id is still ambiguous.
 static void ExchangeIdThenDifferentIdStillLocks(){var l=Acc("exch id lead");var a=Acc("exch id follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);var order=a.Orders[0];
  order.OrderId="695407360007";a.EmitCaptured(order,2,0,NinjaTrader.Cbi.OrderState.Submitted);Drain(e);order.OrderId="695407369999";a.EmitCaptured(order,2,0,NinjaTrader.Cbi.OrderState.Working);Drain(e);
  var dict=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var link=dict.Values.Single().Single();
  Check(link.Follower.Latch.Locked,"a second, different exchange id remains ambiguous and locks");}}
 // Real NinjaTrader reloads today's FILLED orders from the broker after a restart (and after any earlier session). Orders that were already terminal
 // BEFORE Start are history, not unknown live activity: they must not lock the follower at Start, and copying must still work afterwards.
 static void PreSessionTerminalHistoryDoesNotLockStart(){var l=Acc("history lead");var a=Acc("history follow");AccountTelemetry latest=null;
  var old=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","manual-history",DateTime.MaxValue,null);
  old.OrderId="695407360007";old.Filled=1;old.OrderState=NinjaTrader.Cbi.OrderState.Filled;lock(a.Orders)a.Orders.Add(old);
  using(var e=Arm(l,a,t=>latest=t)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"copy still works after history was ignored");Drain(e);Check(latest==null||!latest.Locked,"pre-session filled history must not lock the follower");}}
 static void SameHistoryWrapperCannotHideNewActivity(){
  foreach(bool callback in new[]{true,false})foreach(string id in new[]{"historical",null}){
   var l=Acc("history leader "+callback+id);var a=Acc("history follower "+callback+id);
   var old=LeaderOrder(a,NinjaTrader.Cbi.OrderAction.Buy);old.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;old.OrderId=id;
   a.Orders.Add(old);
   using(var e=Arm(l,a)){
    a.Emit(old);Drain(e);Check(e.Snapshot.Locked==0,"unchanged history is inert");
    if(callback)a.EmitCaptured(old,2,1,NinjaTrader.Cbi.OrderState.Cancelled);
    else{old.OrderState=NinjaTrader.Cbi.OrderState.Working;e.Poll();}
    Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);
    Check(e.Snapshot.Locked==1&&a.Submits==0,"a changed historical order must block entries even before Position updates");
   }
  }
 }
 static void InitializedCopierWrapperWithFillsCannotCertifyFlat(){
  var a=Acc("initialized fill");var order=LeaderOrder(a,NinjaTrader.Cbi.OrderAction.Buy);
  order.Name="KTC>initialized";order.OrderState=NinjaTrader.Cbi.OrderState.Initialized;a.Orders.Add(order);
  Check(CopierEngine.Clean(a,inst),"unfilled copier ghost is inert");
  order.Filled=1;Check(!CopierEngine.Clean(a,inst),"positive fill evidence invalidates the ghost exemption");
 }
 // The guard itself stays: a NEW filled order with no link that appears AFTER Start is unknown activity and still locks.
 static void NewUnlinkedFilledOrderAfterStartStillLocks(){var l=Acc("newfill lead");var a=Acc("newfill follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){var manual=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","manual-new",DateTime.MaxValue,null);
   manual.OrderId="695407369001";manual.Filled=1;manual.OrderState=NinjaTrader.Cbi.OrderState.Filled;lock(a.Orders)a.Orders.Add(manual);e.Poll();Drain(e);Check(latest!=null&&latest.Locked,"a filled order created after Start that this copier did not place must lock");}}
 // History means TERMINAL at Start only. An order that was still working when the session began is never excused, even if it later fills.
 static void WorkingOrderBeforeStartIsNeverHistory(){var l=Acc("workhist lead");var a=Acc("workhist follow");AccountTelemetry latest=null;
  // Start reads the follower's Orders in this order: 1-2 first Clean(), 3-4 pre-session history snapshot, 5-6 post-subscribe Clean() recheck.
  // A WORKING order that is present at the snapshot is live activity and must never be recorded as pre-session history. Make it fill between the
  // snapshot and the recheck while the position callback lags (position still 0): the recheck passes, so only the history rule can still catch it.
  var w=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Limit,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,50,0,"","manual-working",DateTime.MaxValue,null);
  w.OrderId="695407369500";w.OrderState=NinjaTrader.Cbi.OrderState.Working;
  var backing=(List<NinjaTrader.Cbi.Order>)typeof(NinjaTrader.Cbi.Account).GetField("orders",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(a);
  int reads=0;a.OrdersReadHook=()=>{ int n=System.Threading.Interlocked.Increment(ref reads);
    if(n==3){ lock(backing)backing.Add(w); }                                   // present when the history snapshot runs
    if(n==5){ w.Filled=1;w.OrderState=NinjaTrader.Cbi.OrderState.Filled; } };    // filled before the recheck; Position() still 0
  string refusal="";var e=new CopierEngine(x=>{},t=>latest=t,(att,st)=>{},(n,r)=>{});
  using(e){try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});}catch(InvalidOperationException ex){refusal=ex.Message;}
   Drain(e);a.OrdersReadHook=null;e.Poll();Drain(e);
   Check(reads>=6,"the fill landed between snapshot and recheck (reads="+reads+")");
   Check(refusal.IndexOf("latched",StringComparison.OrdinalIgnoreCase)>=0||(latest!=null&&latest.Locked),
     "a working order that filled during Start is unknown live exposure: Start must be refused by the risk latch or the follower must lock (refusal='"+refusal+"')");}}
 static void LeaderSellFromFlatOpensShortAndIsCopied(){var l=Acc("short lead");var a=Acc("short follow");AccountTelemetry latest=null;
  // NinjaTrader's Order Ticket / Chart Trader send OrderAction.Sell even when the leader is FLAT and the order opens a SHORT (the platform has no SellShort for manual orders).
  // A Sell with no leader position to reduce is an ENTRY, not an exit: the follower must copy it as a Sell entry (and later close it), never silently ignore it.
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1));
   Wait(()=>a.Submits==1,"a Sell from a flat leader must be copied as a short entry");
   Check(a.Orders[0].OrderAction==NinjaTrader.Cbi.OrderAction.Sell||a.Orders[0].OrderAction==NinjaTrader.Cbi.OrderAction.SellShort,"follower order is a sell");
   Check(latest==null||!latest.Locked,"copying a short entry must not lock the follower");}}
 static void LeaderBuyCoversShortIsCopiedAsExit(){var l=Acc("cover lead");var a=Acc("cover follow");AccountTelemetry latest=null;
  // Short round trip as NinjaTrader's ticket sends it: Sell (opens short) then Buy (covers). The Buy must be an EXIT: sized to the follower's short, never a new long entry.
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Wait(()=>a.Submits==1,"short entry copied");Drain(e);
   var f=a.Orders[0];f.Filled=2;f.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Short});a.Emit(f);Drain(e);
   // the leader is now short 2 (fixture position), then covers
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Short});
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==2,"cover copied");Drain(e);
   Check(a.Orders[1].OrderAction==NinjaTrader.Cbi.OrderAction.Buy,"follower cover is a Buy");
   Check(a.Orders[1].Quantity==2,"cover is sized to the follower's short (2), got "+a.Orders[1].Quantity);
   Check(latest==null||!latest.Locked,"a normal short round trip must not lock; reason: "+(latest==null?"":latest.Reason));}}
 static void LeaderSellClosingALongStaysAnExit(){var l=Acc("longexit lead");var a=Acc("longexit follow");AccountTelemetry latest=null;
  // Regression guard for the legacy meaning: leader long, then Sell => exit (sized to the follower's long), not a new short.
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==1,"long entry");Fill(a,2);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Wait(()=>a.Submits==2,"exit copied");
   Check(a.Orders[1].Quantity==2,"exit sized to the follower's long (2), got "+a.Orders[1].Quantity);
   Check(latest==null||!latest.Locked,"normal long round trip must not lock");}}
 static void LaterEventsOfAShortOpeningOrderCreateNoSecondFollowerOrder(){var l=Acc("stick lead");var a=Acc("stick follow");
  // A Sell from a flat leader is an ENTRY (short). Later events of the SAME leader order (Working, Filled) arrive while the leader's Position changes; none may create another follower order.
  using(var e=Arm(l,a)){
   var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);o.OrderId="stick-1";l.Emit(o);Wait(()=>a.Submits==1,"entry copied");
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   o.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(o);Drain(e);
   o.Filled=1;o.OrderState=NinjaTrader.Cbi.OrderState.Filled;l.Emit(o);Drain(e);
   Check(a.Submits==1,"later events of the same leader order must not create another follower order (submits="+a.Submits+")");}}
 static void NeverSubmittedCopierOrderDoesNotBlockStart(){var l=Acc("ghost lead");var a=Acc("ghost follow");
  // A copier order left in Initialized (never sent: dry run / failed submit) is not on the market and must not make Start refuse forever.
  var g=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","KTC>ghost",DateTime.MaxValue,null);
  g.OrderState=NinjaTrader.Cbi.OrderState.Initialized;((List<NinjaTrader.Cbi.Order>)typeof(NinjaTrader.Cbi.Account).GetField("orders",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(a)).Add(g);
  Check(CopierEngine.Clean(a,inst),"a never-submitted KTC> order must not count as live activity");
  var logs=new List<string>();var eng=new CopierEngine(m=>{lock(logs)logs.Add(m);},t=>{},(att,m)=>{},(n,r)=>{});
  try{eng.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});try{Wait(()=>eng.EntriesArmed,"arm");}catch(Exception){string[] snap;lock(logs)snap=logs.ToArray();throw new Exception("did not arm with a leftover never-submitted KTC> order; engine log: "+string.Join(" | ",snap));}}finally{eng.Dispose();}}
 static void NeverSubmittedForeignOrderStillBlocksStart(){var l=Acc("foreign lead");var a=Acc("foreign follow");
  var g=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","manual-ticket",DateTime.MaxValue,null);
  g.OrderState=NinjaTrader.Cbi.OrderState.Initialized;((List<NinjaTrader.Cbi.Order>)typeof(NinjaTrader.Cbi.Account).GetField("orders",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(a)).Add(g);
  Check(!CopierEngine.Clean(a,inst),"an Initialized order that is not ours may be about to submit: still blocks Start");}
 static void DirtyReportNamesTheBlockingAccount(){var a=Acc("dirty follow");var b=Acc("clean follow");a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Short});
  var r=CopierEngine.DirtyReport(new[]{a,b},inst);
  Check(r.Contains("dirty follow")&&r.Contains("-2")&&!r.Contains("clean follow"),"report must name only the blocking account and its position: "+r);}
 static void GhostThatLaterFillsStillLocks(){var l=Acc("ghostfill lead");var a=Acc("ghostfill follow");AccountTelemetry latest=null;
  var g=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","KTC>ghost2",DateTime.MaxValue,null);
  g.OrderState=NinjaTrader.Cbi.OrderState.Initialized;
  ((List<NinjaTrader.Cbi.Order>)typeof(NinjaTrader.Cbi.Account).GetField("orders",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(a)).Add(g);
  using(var e=Arm(l,a,t=>latest=t)){
   // the leftover order now actually fills: that is real, unowned exposure and must lock, never be waved through as history
   g.Filled=1;g.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(g);Drain(e);
   Wait(()=>latest!=null&&latest.Locked,"a ghost that later fills must lock the follower");}}
 static void GhostBuyDoesNotStarveTheCoverOfAShort(){var l=Acc("ghostcover lead");var a=Acc("ghostcover follow");AccountTelemetry latest=null;
  // A never-sent copier Buy left in Initialized (dry run residue) must not count as "unknown manual work" that reserves closable exposure,
  // otherwise the real cover Buy of a copied short gets 0 lots and the follower locks after 10s with the short still open.
  var g=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","KTC>ghost3",DateTime.MaxValue,null);
  g.OrderState=NinjaTrader.Cbi.OrderState.Initialized;
  ((List<NinjaTrader.Cbi.Order>)typeof(NinjaTrader.Cbi.Account).GetField("orders",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(a)).Add(g);
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1));Wait(()=>a.Submits==1,"short entry copied");
   var f=a.Orders.Last();f.Filled=1;f.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Short});a.Emit(f);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Short});
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Wait(()=>a.Submits==2,"cover Buy must be submitted with 1 lot even though a never-sent KTC> Buy is lying in the account");
   Check(a.Orders.Last().Quantity==1,"cover sized 1, got "+a.Orders.Last().Quantity);
   Check(latest==null||!latest.Locked,"no lock");}}
 static void ExitAfterCancelledLimitAndSkippedEntryDoesNotLock(){var l=Acc("skipexit lead");var a=Acc("skipexit follow");AccountTelemetry latest=null;
  // Real-NT sequence (Sim101 -> Lucid/Tradeify, cap 1 lot): leader parks a passive Buy Limit (copied), cancels it (follower cancelled), then buys 2 (above the cap:
  // entry skipped, no order) and sells 1. The follower owns nothing, so that exit has nothing to close and must be ignored; a 10s lock strands a flat follower.
  var e=new CopierEngine(m=>{},t=>latest=t,(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{CapBehavior="Skip",MaxContracts=1,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);o.OrderType=NinjaTrader.Cbi.OrderType.Limit;o.LimitPrice=30700;o.OrderId="lim-1";l.Emit(o);Wait(()=>a.Submits==1,"limit copied");
   var fo=a.Orders.Last();fo.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(fo);Drain(e);
   o.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(o);Drain(e);
   fo.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(fo);Drain(e);
   int before=a.Submits;
   var b2=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2);b2.OrderId="buy-2";l.Emit(b2);Drain(e);
   Check(a.Submits==before,"2-lot entry is above the 1-lot cap and must be skipped");
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var s1=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);s1.OrderId="sell-1";l.Emit(s1);Drain(e);
   System.Threading.Thread.Sleep(11500);e.Poll();Drain(e);
   Check(a.Submits==before,"nothing to close: no follower order");
   Check(latest==null||!latest.Locked,"flat follower must not be locked by the leader's exit after a skipped entry; reason: "+(latest==null?"":latest.Reason));}finally{e.Dispose();}}
 static void ExitAfterEarlierRoundTripsAndSkippedEntryDoesNotLock(){var l=Acc("rt2 lead");var a=Acc("rt2 follow");AccountTelemetry latest=null;
  // Real-NT sequence behind the OPEN ISSUE: TWO completed round trips in the same session (each ends with ExitCompleted and Following=false; the user re-ticks),
  // then a passive Limit that is cancelled, a Buy 2 above the 1-lot cap (skipped) and a leader Sell 1. The old filled entry links must not make that last exit "wait for
  // closable exposure" and lock a flat follower after 10s.
  var e=new CopierEngine(m=>{},t=>latest=t,(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{CapBehavior="Skip",MaxContracts=1,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   for(int rt=0;rt<2;rt++){
    var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderId="rt-in-"+rt;l.Emit(en);Wait(()=>a.Submits==rt*2+1,"entry copied "+rt);
    var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(fi);Drain(e);
    l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
    var ex=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);ex.OrderId="rt-out-"+rt;l.Emit(ex);Wait(()=>a.Submits==rt*2+2,"exit copied "+rt);
    var fx=a.Orders.Last();fx.Filled=1;fx.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Emit(fx);Drain(e);l.Positions.Clear();
    e.SetFollowing(a.Name,true);Drain(e);Check(latest!=null&&latest.Following&&!latest.Locked,"re-followed after round trip "+rt);}
   int before=a.Submits;
   var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);o.OrderType=NinjaTrader.Cbi.OrderType.Limit;o.LimitPrice=30700;o.OrderId="rt-lim";l.Emit(o);Wait(()=>a.Submits==before+1,"limit copied");
   var fo=a.Orders.Last();fo.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(fo);Drain(e);
   o.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(o);Drain(e);fo.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(fo);Drain(e);
   before=a.Submits;
   var b2=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2);b2.OrderId="rt-buy2";l.Emit(b2);Drain(e);
   Check(a.Submits==before,"2-lot entry is above the 1-lot cap and must be skipped");
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var s1=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);s1.OrderId="rt-sell1";l.Emit(s1);Drain(e);
   System.Threading.Thread.Sleep(11500);e.Poll();Drain(e);
   Check(a.Submits==before,"nothing to close: no follower order");
   Check(latest==null||!latest.Locked,"flat follower must not be locked by the leader's exit after earlier round trips and a skipped entry; reason: "+(latest==null?"":latest.Reason));}finally{e.Dispose();}}
 // Real-NT finding 2026-10-13: a 1-lot long, then the leader places a protective STOP (Sell 1) and a profit-target LIMIT (Sell 1) with no OCO between them.
 // Together they ask for 2 lots of exit capacity on a 1-lot position. The stop is copied; the target must NOT make the engine lock the follower after 10 s
 // and must not send an exit that could over-close. Whatever the engine decides (copy under an engine-owned OCO, or refuse visibly) the follower must stay usable.
 // Parameterless regression: offline.py now discovers this previously expected-RED case.
 // Real NT 2026-10-15: after a 1-lot Market entry, a lone leader Sell StopMarket carrying an OCO id (no second leg) was copied to NO follower,
 // then every follower locked "Exit could not obtain closable exposure within 10s". A lone OCO stop must be copied like a stop without an id.
 static void LoneOcoStopAfterEntryIsCopied(){LoneStopAfterEntry("KT4a");}
 static void LoneStopWithoutOcoAfterEntryIsCopied(){LoneStopAfterEntry("");}
 // Same as real NT: an earlier leader Limit entry was copied, its quantity raised 1->2 above Max 1, then cancelled; only then the Market entry and the lone OCO stop.
 static void LoneOcoStopAfterCancelledLimitIsCopied(){LoneStopAfterCancelledLimit("KT4a",true);}
 static void LoneStopAfterCancelledLimitIsCopied(){LoneStopAfterCancelledLimit("",true);}
 static void LoneOcoStopAfterCancelledLimitNoQtyRaiseIsCopied(){LoneStopAfterCancelledLimit("KT4a",false);}
 static void LoneStopAfterCancelledLimit(string oco,bool raise){var l=Acc("lone2 lead"+oco+raise);var a=Acc("lone2 follow"+oco+raise);AccountTelemetry latest=null;var messages=new List<string>();
  var e=new CopierEngine(m=>{lock(messages)messages.Add(m);},t=>latest=t,(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var lim=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);lim.LimitPrice=28000;lim.OrderId="lone2-lim";lim.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(lim);Wait(()=>a.Submits==1,"limit copied");
   var fl=a.Orders.Last();fl.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(fl);Drain(e);
   lim.LimitPrice=27990;l.Emit(lim);Drain(e);Wait(()=>a.Changes>=1,"price change copied");fl.LimitPrice=27990;fl.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(fl);Drain(e);
   if(raise){lim.Quantity=2;l.Emit(lim);Drain(e);}
   lim.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(lim);Wait(()=>a.Cancels>=1,"cancel copied");fl.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(fl);Drain(e);
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderType=NinjaTrader.Cbi.OrderType.Market;en.LimitPrice=0;en.OrderId="lone2-in";l.Emit(en);Wait(()=>a.Submits==2,"entry copied");
   var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(fi);Drain(e);
   a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   en.Filled=1;en.OrderState=NinjaTrader.Cbi.OrderState.Filled;l.Emit(en);l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,oco,1);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=29600;stop.LimitPrice=0;stop.OrderId="lone2-stop";
   stop.OrderState=NinjaTrader.Cbi.OrderState.Accepted;l.Emit(stop);
   for(int i=0;i<30&&a.Submits<3;i++){System.Threading.Thread.Sleep(100);e.Poll();Drain(e);}
   string ms;lock(messages)ms=string.Join(" | ",messages.Skip(Math.Max(0,messages.Count-8)));
   Check(a.Submits==3,"lone OCO stop copied after a cancelled limit; submits="+a.Submits+" locked="+(latest!=null&&latest.Locked)+" reason="+(latest==null?"":latest.Reason)+" log: "+ms);
   Check(latest==null||!latest.Locked,"follower not locked: "+(latest==null?"":latest.Reason));
  }finally{e.Dispose();}
 }
 // Real NT 2026-10-15: a follower whose copied entry was REJECTED (account at its loss limit) logged "leader exit ignored, nothing to close" every second
 // once the leader placed a lone OCO stop: the OCO group kept claiming the rejected entry's planned lot and every Poll re-armed the exit. Log at most once.
 static void RejectedEntryLoneOcoStopDoesNotFloodLog(){var l=Acc("flood lead");var a=Acc("flood follow");var messages=new List<string>();
  var e=new CopierEngine(m=>{lock(messages)messages.Add(m);},t=>{},(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderType=NinjaTrader.Cbi.OrderType.Market;en.LimitPrice=0;en.OrderId="flood-in";l.Emit(en);Wait(()=>a.Submits==1,"entry copied");
   var fr=a.Orders.Last();fr.OrderState=NinjaTrader.Cbi.OrderState.Rejected;a.Emit(fr);Drain(e);
   en.Filled=1;en.OrderState=NinjaTrader.Cbi.OrderState.Filled;l.Emit(en);l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"FL1",1);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=29600;stop.LimitPrice=0;stop.OrderId="flood-stop";
   stop.OrderState=NinjaTrader.Cbi.OrderState.Accepted;l.Emit(stop);Drain(e);
   for(int i=0;i<20;i++){System.Threading.Thread.Sleep(50);e.Poll();Drain(e);}
   int n;lock(messages)n=messages.Count(m=>m.Contains("nothing to close"));
   Check(n<=1,"'nothing to close' logged "+n+" times over 20 polls");
   Check(a.Submits==1,"nothing sent after the rejected entry: submits="+a.Submits);
  }finally{e.Dispose();}
 }
 // Real NT 2026-10-15 (Tradeify / Tradovate): Account.Change raises ChangePending at once with the OLD stop price; the new price arrives only with the
 // provider's Accepted ~1 s later. The engine treated each ChangePending as "price still old" and re-sent Change: 140-350 Changes per account for 2 leader moves.
 // One leader move must produce exactly one follower Change while the provider has not answered.
 // A provider that refuses the Change answers Accepted with the OLD price. That answer must not trigger a re-send (a resend loop at provider speed).
 // After the refusal, a fresh leader move is still copied. A follower whose order really matches the sent values stops waiting (see the test below).
 // The wait ends once the provider answers with exactly what was sent. After that the order's own price is the truth again, as before this fix:
 // a follower stop moved by hand is put back to the leader's price on the next leader update.
 static void AcknowledgedChangeEndsTheWait(){var l=Acc("ack lead");var a=Acc("ack follow");
  var e=new CopierEngine(m=>{},t=>{},(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderType=NinjaTrader.Cbi.OrderType.Market;en.LimitPrice=0;en.OrderId="ack-in";l.Emit(en);Wait(()=>a.Submits==1,"entry copied");
   var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(fi);Drain(e);
   a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   en.Filled=1;en.OrderState=NinjaTrader.Cbi.OrderState.Filled;l.Emit(en);l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=29600;stop.LimitPrice=0;stop.OrderId="ack-stop";
   stop.OrderState=NinjaTrader.Cbi.OrderState.Accepted;l.Emit(stop);Wait(()=>a.Submits==2,"stop copied");
   var fs=a.Orders.Last();fs.OrderState=NinjaTrader.Cbi.OrderState.Accepted;a.Emit(fs);Drain(e);
   stop.StopPrice=29620;l.Emit(stop);Wait(()=>a.Changes==1,"move copied");Drain(e);
   Check(fs.StopPrice==29620,"follower acknowledged at 29620: "+fs.StopPrice);
   // moved by hand on the follower, provider reports it
   fs.StopPrice=29500;fs.OrderState=NinjaTrader.Cbi.OrderState.Accepted;a.Emit(fs);Drain(e);
   l.Emit(stop);for(int i=0;i<10&&a.Changes<2;i++){System.Threading.Thread.Sleep(30);e.Poll();Drain(e);}
   Check(a.Changes==2&&fs.StopPrice==29620,"next leader update puts it back: Changes="+a.Changes+" stop="+fs.StopPrice);
  }finally{e.Dispose();}
 }
 static void RefusedChangeIsNotResentInALoop(){var l=Acc("refuse lead");var a=Acc("refuse follow");
  var e=new CopierEngine(m=>{},t=>{},(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderType=NinjaTrader.Cbi.OrderType.Market;en.LimitPrice=0;en.OrderId="refuse-in";l.Emit(en);Wait(()=>a.Submits==1,"entry copied");
   var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(fi);Drain(e);
   a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   en.Filled=1;en.OrderState=NinjaTrader.Cbi.OrderState.Filled;l.Emit(en);l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=29600;stop.LimitPrice=0;stop.OrderId="refuse-stop";
   stop.OrderState=NinjaTrader.Cbi.OrderState.Accepted;l.Emit(stop);Wait(()=>a.Submits==2,"stop copied");
   var fs=a.Orders.Last();fs.OrderState=NinjaTrader.Cbi.OrderState.Accepted;a.Emit(fs);Drain(e);
   // provider refuses every Change: answers Accepted at the old price
   a.IgnoreChangeQuantity=1;a.SuppressChangeAck=true;a.ChangeHook=o=>{o.OrderState=NinjaTrader.Cbi.OrderState.Accepted;a.Emit(o);};
   stop.StopPrice=29620;l.Emit(stop);
   for(int i=0;i<20;i++){System.Threading.Thread.Sleep(30);e.Poll();Drain(e);}
   Check(a.Changes==1,"refused Change answered at the old price is not re-sent: Changes="+a.Changes);
   stop.StopPrice=29640;l.Emit(stop);
   for(int i=0;i<20;i++){System.Threading.Thread.Sleep(30);e.Poll();Drain(e);}
   Check(a.Changes==2,"a new leader move is still copied once: Changes="+a.Changes);
  }finally{e.Dispose();}
 }
 static void ChangePendingWithOldPriceDoesNotResendChange(){var l=Acc("storm lead");var a=Acc("storm follow");
  var e=new CopierEngine(m=>{},t=>{},(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderType=NinjaTrader.Cbi.OrderType.Market;en.LimitPrice=0;en.OrderId="storm-in";l.Emit(en);Wait(()=>a.Submits==1,"entry copied");
   var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(fi);Drain(e);
   a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   en.Filled=1;en.OrderState=NinjaTrader.Cbi.OrderState.Filled;l.Emit(en);l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=29600;stop.LimitPrice=0;stop.OrderId="storm-stop";
   stop.OrderState=NinjaTrader.Cbi.OrderState.Accepted;l.Emit(stop);Wait(()=>a.Submits==2,"stop copied");
   var fs=a.Orders.Last();fs.OrderState=NinjaTrader.Cbi.OrderState.Accepted;a.Emit(fs);Drain(e);
   // provider: Change is not applied yet; ChangePending is raised synchronously with the old price.
   a.IgnoreChangeQuantity=1;a.SuppressChangeAck=true;a.ChangeHook=o=>{o.OrderState=NinjaTrader.Cbi.OrderState.ChangePending;a.Emit(o);};
   stop.StopPrice=29620;l.Emit(stop);
   for(int i=0;i<20;i++){System.Threading.Thread.Sleep(30);e.Poll();Drain(e);}
   int afterOne=a.Changes;
   Check(afterOne==1,"one leader move, provider not answered yet: follower Changes="+afterOne);
   // provider accepts the new price
   a.ChangeHook=null;fs.StopPrice=29620;fs.OrderState=NinjaTrader.Cbi.OrderState.Accepted;a.Emit(fs);Drain(e);
   for(int i=0;i<10;i++){System.Threading.Thread.Sleep(30);e.Poll();Drain(e);}
   Check(a.Changes==afterOne,"accepted at the requested price: nothing more sent; Changes="+a.Changes);
   // a second leader move is still copied once
   a.ChangeHook=o=>{o.OrderState=NinjaTrader.Cbi.OrderState.ChangePending;a.Emit(o);};
   stop.StopPrice=29640;l.Emit(stop);
   for(int i=0;i<20;i++){System.Threading.Thread.Sleep(30);e.Poll();Drain(e);}
   Check(a.Changes==afterOne+1,"second leader move copied exactly once; Changes="+a.Changes);
   a.ChangeHook=null;fs.StopPrice=29640;fs.OrderState=NinjaTrader.Cbi.OrderState.Accepted;a.Emit(fs);Drain(e);
  }finally{e.Dispose();}
 }
 static void LoneStopAfterEntry(string oco){var l=Acc("lone lead "+oco);var a=Acc("lone follow "+oco);AccountTelemetry latest=null;var messages=new List<string>();
  var e=new CopierEngine(m=>{lock(messages)messages.Add(m);},t=>latest=t,(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderType=NinjaTrader.Cbi.OrderType.Market;en.LimitPrice=0;en.OrderId="lone-in";l.Emit(en);Wait(()=>a.Submits==1,"entry copied");
   var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(fi);Drain(e);
   a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   en.Filled=1;en.OrderState=NinjaTrader.Cbi.OrderState.Filled;l.Emit(en);l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,oco,1);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=29600;stop.LimitPrice=0;stop.OrderId="lone-stop";
   stop.OrderState=NinjaTrader.Cbi.OrderState.Accepted;l.Emit(stop);
   for(int i=0;i<30&&a.Submits<2;i++){System.Threading.Thread.Sleep(100);e.Poll();Drain(e);}
   string ms;lock(messages)ms=string.Join(" | ",messages.Skip(Math.Max(0,messages.Count-6)));
   Check(a.Submits==2,"lone stop (oco='"+oco+"') copied to the follower; submits="+a.Submits+" locked="+(latest!=null&&latest.Locked)+" reason="+(latest==null?"":latest.Reason)+" log: "+ms);
   Check(a.Orders.Last().OrderType==NinjaTrader.Cbi.OrderType.StopMarket&&a.Orders.Last().OrderAction==NinjaTrader.Cbi.OrderAction.Sell&&a.Orders.Last().Quantity==1,"copied as Sell StopMarket 1");
   Check(latest==null||!latest.Locked,"follower not locked: "+(latest==null?"":latest.Reason));
  }finally{e.Dispose();}
 }
 static NinjaTrader.Cbi.Account Acc2(string name,NinjaTrader.Cbi.Provider p){var x=Acc(name);x.Provider=p;return x;}
 static void DisconnectedAccountIsNotListed(){
  var gone=Acc2("GONE 1",NinjaTrader.Cbi.Provider.Live);var sim=Acc2("Playback gone",NinjaTrader.Cbi.Provider.Playback);var live=Acc2("HERE 1",NinjaTrader.Cbi.Provider.Simulator);
  gone.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;sim.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;
  Check(!CopierEngine.Listable(gone)&&!CopierEngine.Listable(sim),"disconnected accounts are not listed");
  Check(CopierEngine.Listable(live),"a connected account is listed");
  var noconn=Acc2("NO CONN",NinjaTrader.Cbi.Provider.Simulator);noconn.Connection=null;Check(!CopierEngine.Listable(noconn),"an account without a connection is not listed");
  sim.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Connected;Check(CopierEngine.Listable(sim),"listed again once it reconnects");
 }
 static void StopAndTargetWithoutOcoDoNotLockFollower(){var l=Acc("stp lead");var a=Acc("stp follow");AccountTelemetry latest=null;var messages=new List<string>();
  var e=new CopierEngine(m=>messages.Add(m),t=>latest=t,(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderId="stp-in";l.Emit(en);Wait(()=>a.Submits==1,"entry copied");
   var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(fi);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=30700;stop.LimitPrice=0;stop.OrderId="stp-stop";l.Emit(stop);Wait(()=>a.Submits==2,"stop copied");
   var fs=a.Orders.Last();fs.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(fs);Drain(e);
   var tgt=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);tgt.OrderType=NinjaTrader.Cbi.OrderType.Limit;tgt.LimitPrice=30790;tgt.OrderId="stp-tgt";l.Emit(tgt);Drain(e);
   System.Threading.Thread.Sleep(11500);e.Poll();Drain(e);
   Check(latest==null||!latest.Locked,"stop + target on a 1-lot position must not lock the follower after 10 s; reason: "+(latest==null?"":latest.Reason));
   Check(a.Submits==2&&a.Cancels==0&&a.Changes==0&&a.Flattens==0,"only entry and stop sent; sole protection untouched");
   Check(messages.Any(m=>m.Contains("leader exit refused — no independent exit capacity")),"refusal is visible");
   var links=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   var refused=links.Values.SelectMany(v=>v).Single(x=>x.Latest.Source==tgt);
   Check(refused.Cancelled&&!refused.Waiting&&refused.Order==null&&fs.Quantity==1,"refused target cannot retry or consume capacity");
   tgt.LimitPrice+=1;l.Emit(tgt);e.Poll();Drain(e);Check(a.Submits==2,"poll and amendment do not revive refused intent");
   Check(latest!=null&&latest.Following&&!latest.Locked,"follower remains usable");
   Check(a.Orders.Where(o=>o.OrderAction==NinjaTrader.Cbi.OrderAction.Sell&&(o.OrderState==NinjaTrader.Cbi.OrderState.Working||o.OrderState==NinjaTrader.Cbi.OrderState.Submitted||o.OrderState==NinjaTrader.Cbi.OrderState.Accepted||o.OrderState==NinjaTrader.Cbi.OrderState.Initialized)).Sum(o=>o.Quantity)<=1,"independent live exit quantity stays within owned lot");}
  finally{e.Dispose();}}
 // Real-NT finding 2026-10-13 (B): the leader still holds a stop and a target under ONE OCO group (both copied, 1 lot each, 1-lot position) and then sends a
 // MARKET Sell 1 to close without cancelling them first. The follower already has 1 lot of working exit orders, so the market exit saw no free closable exposure,
 // waited 10 s and locked the account. A copied market close is the one exit that must reach the follower, because it is what the leader actually did.
 static void MarketCloseWhileProtectionStillWorkingDoesNotLockFollower(){var l=Acc("mkc lead");var a=Acc("mkc follow");AccountTelemetry latest=null;
  var e=new CopierEngine(m=>{},t=>latest=t,(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1,Target=100,CopyAtm=true},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderId="mkc-in";l.Emit(en);Wait(()=>a.Submits==1,"entry copied");
   var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(fi);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"mkc oco",1);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=30650;stop.LimitPrice=0;stop.OrderId="mkc-stop";l.Emit(stop);Wait(()=>a.Submits==2,"stop copied");
   var fs=a.Orders.Last();fs.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(fs);Drain(e);
   var tgt=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"mkc oco",1);tgt.OrderType=NinjaTrader.Cbi.OrderType.Limit;tgt.LimitPrice=30850;tgt.OrderId="mkc-tgt";l.Emit(tgt);Wait(()=>a.Submits==3,"target copied");
   var ft=a.Orders.Last();ft.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(ft);Drain(e);
   int before=a.Submits;
   var mk=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);mk.OrderType=NinjaTrader.Cbi.OrderType.Market;mk.LimitPrice=0;mk.OrderId="mkc-mkt";l.Emit(mk);Drain(e);
   System.Threading.Thread.Sleep(11500);e.Poll();Drain(e);
   Check(latest==null||!latest.Locked,"a leader market close with protection still working must not lock the follower; reason: "+(latest==null?"":latest.Reason));
   Check(a.Orders.Where(o=>o.OrderAction==NinjaTrader.Cbi.OrderAction.Sell&&o.OrderType==NinjaTrader.Cbi.OrderType.Market).Sum(o=>o.Quantity)<=1,"never more than the 1 held lot is market-sold");}
  finally{e.Dispose();}}
 // Pins OrphanedExitsCancelled: an independent stop (no OCO id) is copied; the leader then closes at MARKET. Once the follower's market exit fills and the ledger is flat,
 // the copier must cancel its own now-orphaned stop (it could otherwise open a reversal when price reaches it).
 static void MarketExitFillCancelsOwnOrphanedStopWithoutOco(){var l=Acc("orp lead");var a=Acc("orp follow");AccountTelemetry latest=null;
  var e=new CopierEngine(m=>{},t=>latest=t,(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1,Target=100,CopyAtm=true},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderId="orp-in";l.Emit(en);Wait(()=>a.Submits==1,"entry copied");
   var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(fi);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=30650;stop.LimitPrice=0;stop.OrderId="orp-stop";l.Emit(stop);Wait(()=>a.Submits==2,"stop copied");
   var fs=a.Orders.Last();fs.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(fs);Drain(e);
   var mk=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);mk.OrderType=NinjaTrader.Cbi.OrderType.Market;mk.LimitPrice=0;mk.OrderId="orp-mkt";l.Emit(mk);Wait(()=>a.Submits==3,"market exit copied while the stop still works");
   // Real NinjaTrader reports the order Fill ~10 ms BEFORE the position update. Reproduce that order deterministically: the fill is captured first, the position drops after.
   var fm=a.Orders.Last();fm.Filled=1;fm.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(fm);Drain(e);
   a.Positions.Clear();e.Poll();Drain(e);e.Poll();Drain(e);
   Check(a.Cancels==1&&fs.OrderState==NinjaTrader.Cbi.OrderState.Cancelled,"the orphaned stop is cancelled exactly once, whichever engine path does it; cancels="+a.Cancels+" stop state="+fs.OrderState);
   Check(latest==null||!latest.Locked,"no lock on the clean market close; reason: "+(latest==null?"":latest.Reason));}
  finally{e.Dispose();}}
 static void VetoedMarketCloseRetirementKeepsWorkingLegsInCycle(){
  var l=Acc("veto leader");var a=Acc("veto follower");
  using(var e=Arm(l,a)){
   var entry=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);
   l.Emit(entry);Drain(e);FillAtPosition(e,entry,2);FillAtPosition(e,a.Orders.Single(),2);
   foreach(int price in new[]{95,110}){l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"bracket",2,price));Drain(e);}
   var close=MarketSell(e,l,2);FillAtPosition(e,close,0);
   var legs=a.Orders.Skip(1).Take(2).Select(o=>ExitLink(e,o)).ToArray();
   var market=a.Orders.Last();var release=new ManualResetEvent(false);
   legs[0].Follower.Dispatcher.Post(()=>release.WaitOne());
   try{
    a.Positions.Clear();market.Filled=2;market.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(market);
    Wait(()=>legs.All(x=>x.CancelState==CommandState.Queued),"both market-close cancellations queued");
    // Invalidate the captured proof and withhold a new flat position until after rollback.
    lock(a.Positions)a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
    a.Emit(market);
   }finally{release.Set();}
   Drain(e);
   Check(a.CancelAttempts==0&&legs.All(x=>x.ObservedState==NinjaTrader.Cbi.OrderState.Working&&
    !x.FlatRetired&&!x.Cancelled&&!x.OcoRetired&&!x.CancellationRequested&&x.CancelState==CommandState.None),
    "an unsent cancel must keep each working leg in the active cycle; "+Probe(a));
   a.Positions.Clear();e.Poll();Drain(e);e.Poll();Drain(e);
   Check(a.CancelAttempts==2&&legs.All(x=>x.FlatRetired)&&e.Snapshot.Locked==0,"fresh flat evidence retires both legs once");
  }
 }
 static void MarketCloseRetiresOcoOnlyAfterSettledFlat(){
  foreach(int side in new[]{1,-1}){
   var l=Acc("close leader "+side);var a=Acc("close follower "+side);
   a.AsyncCancel=side<0;
   using(var e=Arm(l,a)){
    var entry=LeaderOrder(l,side>0?NinjaTrader.Cbi.OrderAction.Buy:NinjaTrader.Cbi.OrderAction.SellShort);
    l.Emit(entry);Drain(e);FillAtPosition(e,entry,side*2);FillAtPosition(e,a.Orders.Single(),side*2);
    var action=side>0?NinjaTrader.Cbi.OrderAction.Sell:NinjaTrader.Cbi.OrderAction.BuyToCover;
    var stop=LeaderOrder(l,action,"bracket");stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;
    stop.StopPrice=100-5*side;stop.LimitPrice=0;l.Emit(stop);Drain(e);
    l.Emit(LeaderLimit(l,action,"bracket",2,100+10*side));Drain(e);
    var close=LeaderOrder(l,action);close.OrderType=NinjaTrader.Cbi.OrderType.Market;close.LimitPrice=0;
    l.Emit(close);Drain(e);FillAtPosition(e,close,0);
    Check(a.Submits==4&&a.Cancels==0,"market acceptance alone cannot retire protection");
    var copy=a.Orders.Last();copy.Filled=1;copy.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;SetPos(a,1);a.Emit(copy);Drain(e);
    Check(a.Cancels==0,"partial close still needs protection");
    copy.Filled=2;copy.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(copy);Drain(e);
    Check(a.Cancels==0,"wait for Position to agree with the closing fills");
    a.Positions.Clear();e.Poll();Drain(e);e.Poll();Drain(e);
    if(a.AsyncCancel){
     Check(a.CancelAttempts==2&&!e.CanClose(),"do not repeat cancellations or detach before acknowledgement");
     foreach(var leg in a.Orders.Skip(1).Take(2)){leg.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(leg);Drain(e);}
    }
    Check(a.CancelAttempts==2&&a.Orders.Skip(1).Take(2).All(x=>x.OrderState==NinjaTrader.Cbi.OrderState.Cancelled),
     "an independent market fill closed all owned lots so neither OCO leg may reverse the account; "+Probe(a));
    Check(e.Snapshot.Locked==0&&e.CanClose(),"confirmed flat and both cancellations acknowledged");
    FillAtPosition(e,a.Orders[1],-2*side);
    Check(e.Snapshot.Locked==1&&!e.CanClose()&&a.Submits==4,"a late bracket fill is new exposure requiring manual review");
   }
  }
 }
 // Pins the limit of the fix: only the copier's own NON-market exits are ignored. Two leader MARKET exits for a 1-lot position must still reserve against each other,
 // so at most 1 lot is ever market-sold.
 static void TwoMarketExitsStillNeverOverCloseOneLot(){var l=Acc("two lead");var a=Acc("two follow");
  var e=new CopierEngine(m=>{},t=>{},(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1,Target=100,CopyAtm=true},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   var en=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);en.OrderId="two-in";l.Emit(en);Wait(()=>a.Submits==1,"entry copied");
   var fi=a.Orders.Last();fi.Filled=1;fi.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(fi);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var m1=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);m1.OrderType=NinjaTrader.Cbi.OrderType.Market;m1.LimitPrice=0;m1.OrderId="two-m1";l.Emit(m1);Wait(()=>a.Submits==2,"first market exit copied");
   var f1=a.Orders.Last();f1.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(f1);Drain(e);
   var m2=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);m2.OrderType=NinjaTrader.Cbi.OrderType.Market;m2.LimitPrice=0;m2.OrderId="two-m2";l.Emit(m2);Drain(e);
   Check(a.Orders.Where(o=>o.OrderAction==NinjaTrader.Cbi.OrderAction.Sell&&o.OrderType==NinjaTrader.Cbi.OrderType.Market).Sum(o=>o.Quantity)<=1,"two market exits must never sell more than the 1 held lot; submits="+a.Submits);}
  finally{e.Dispose();}}
// ---- Disconnect / reconnect (no catch-up, per-account isolation) and partial fills. Fake sink only.
 static void Disc(NinjaTrader.Cbi.Account a){a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;}
 static void Reco(NinjaTrader.Cbi.Account a){a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Connected;}
 static void LeaderDisconnectLocksFollowersAndNothingIsCaughtUpAfterReconnect(){var l=Acc("ldisc lead");var a=Acc("ldisc a");var b=Acc("ldisc b");int locks=0;
  using(var e=new CopierEngine(s=>{},t=>{},(att,s)=>{},(n,r)=>Interlocked.Increment(ref locks))){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   Disc(l);e.Poll();Wait(()=>locks==2,"both followers latched when the leader disconnects");
   Check(!e.EntriesArmed,"entries stop when the leader is gone");
   Reco(l);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);e.Poll();Drain(e);
   Check(a.Submits==0&&b.Submits==0,"a leader order after the reconnect is not copied: the sessions stay locked until the user restarts");}}
 // Real NT 2026-10-21: leader disconnected while every follower was flat with nothing working. The followers locked (correct), but Stop when
 // flat stayed refused until each one was flattened by hand, because the lock also marked its execution evidence unresolved. A FLAT, quiet
 // follower holds no evidence: Stop must detach after the position-lag grace, and the lock must stay until an explicit unlock.
 static void LeaderDisconnectWhileAllFlatAllowsStopAndKeepsLocks(){var l=Acc("ldflat lead");var a=Acc("ldflat a");var b=Acc("ldflat b");var locked=new List<string>();
  using(var e=new CopierEngine(s=>{},t=>{},(att,s)=>{},(n,r)=>{lock(locked)locked.Add(n);})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   Disc(l);e.Poll();Drain(e);Wait(()=>{lock(locked)return locked.Count==2;},"both followers latched");
   Reco(l);Thread.Sleep(3300);e.Poll();Drain(e);
   e.StopFlat();Drain(e);
   Check(!e.Attached,"flat, quiet followers after a leader disconnect must not block Stop when flat");
   Check(a.Submits==0&&b.Submits==0&&a.Flattens==0&&b.Flattens==0,"nothing was sent to make Stop possible");
   lock(locked)Check(locked.Count==2,"the leader-disconnect locks stay (only an explicit unlock clears them)");}}
 // Counterpart: a follower still HOLDING a copied position when the leader drops keeps the session attached (no silent detach).
 static void LeaderDisconnectWhileHoldingStillBlocksStop(){var l=Acc("ldhold lead");var a=Acc("ldhold a");
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);
   Disc(l);e.Poll();Drain(e);Reco(l);Thread.Sleep(3300);e.Poll();Drain(e);
   e.StopFlat();Drain(e);
   Check(e.Attached,"a follower with an open copied position must keep Stop refused");}}
 // Counterpart: a copied entry still WORKING (not filled) when the leader drops keeps Stop refused until it is terminal.
 static void LeaderDisconnectWithWorkingEntryStillBlocksStop(){var l=Acc("ldwork lead");var a=Acc("ldwork a");
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");
   a.AsyncCancel=true;var o=a.Orders[0];o.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(o);Drain(e);
   Disc(l);e.Poll();Drain(e);Reco(l);Thread.Sleep(3300);e.Poll();Drain(e);
   e.StopFlat();Drain(e);
   Check(e.Attached,"a working copied entry must keep Stop refused after a leader disconnect");}}
 // Review of the fix above: leader and follower share a connection and both drop. The follower's cached Positions / Orders cannot prove it
 // flat, so Stop must stay refused while it is disconnected.
 static void SharedConnectionDropKeepsStopRefused(){var l=Acc("ldshare lead");var a=Acc("ldshare a");
  using(var e=Arm(l,a)){
   Disc(l);Disc(a);e.Poll();Drain(e);Thread.Sleep(3300);e.Poll();Drain(e);
   e.StopFlat();Drain(e);
   Check(e.Attached,"a follower that is itself disconnected must not be detached on cached provider state");}}
 // Review of the fix above: if the leader-disconnect lock cannot be written to disk, Stop must stay refused (the lock is not durable).
 static void LeaderDisconnectLockNotDurableKeepsStopRefused(){var l=Acc("ldpers lead");var a=Acc("ldpers a");
  using(var e=Arm(l,a,null,(n,r)=>{throw new System.IO.IOException("synthetic latch write failed");})){
   Disc(l);e.Poll();Drain(e);Reco(l);Thread.Sleep(3300);e.Poll();Drain(e);
   e.StopFlat();Drain(e);
   Check(e.Attached,"a lock that could not be persisted must keep Stop refused");}}
 static void FollowerDisconnectLocksOnlyThatFollowerAndMissedOrdersAreNeverCaughtUp(){var l=Acc("fdisc lead");var a=Acc("fdisc a");var b=Acc("fdisc b");var locked=new List<string>();
  using(var e=new CopierEngine(s=>{},t=>{},(att,s)=>{},(n,r)=>{lock(locked)locked.Add(n);})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   Disc(a);e.Poll();Wait(()=>{lock(locked)return locked.Contains(a.Name);},"A latched on disconnect");
   lock(locked)Check(!locked.Contains(b.Name),"B must not be locked by A's disconnect");
   var gap=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);gap.OrderId="gap-1";l.Emit(gap);Wait(()=>b.Submits==1,"B still copies while A is down");Drain(e);
   Check(a.Submits==0,"nothing is sent to a disconnected follower");
   Reco(a);e.Poll();Drain(e);
   Check(a.Submits==0,"A is not caught up with the entry it missed");
   var later=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);later.OrderId="after-1";l.Emit(later);Drain(e);
   Check(a.Submits==0,"A stays locked after the reconnect: a latch is cleared only by an explicit validated unlock");}}
 static void FollowerDisconnectedWhileHoldingKeepsPositionLockedAndDoesNotAutoExit(){var l=Acc("fdisch lead");var a=Acc("fdisch a");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);
   Disc(a);e.Poll();Drain(e);Check(latest!=null&&latest.Locked,"disconnect locks the holding follower");
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Drain(e);
   Reco(a);e.Poll();Drain(e);
   Check(a.Submits==1,"the exit the follower missed while disconnected is not sent automatically; the user flattens it by hand");
   Check(latest.Locked&&!latest.Following,"still locked and not following after the reconnect");}}
 static void ProtectiveOrderSurvivesFollowerDisconnectAndReconnect(){var l=Acc("fdiscp lead");var a=Acc("fdiscp a");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"oco-d",2,110));Wait(()=>a.Submits==2,"protective target");Drain(e);
   var tgt=a.Orders[1];
   Disc(a);e.Poll();Drain(e);Reco(a);e.Poll();Drain(e);
   Check(tgt.OrderState==NinjaTrader.Cbi.OrderState.Working&&a.Cancels==0,"an existing protective order is never cancelled by a disconnect or reconnect");
   Check(a.Submits==2,"no new order after the reconnect");}}
 static void PartialEntryFillThenLeaderExitIsSizedToWhatWasFilled(){var l=Acc("pf1 lead");var a=Acc("pf1 a");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry 4");Fill(a,2);Drain(e);
   Check(a.Orders[0].OrderState==NinjaTrader.Cbi.OrderState.PartFilled,"fixture: entry is part filled 2 of 4");
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=4,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",4));Wait(()=>a.Submits>=2,"exit copied");Drain(e);
   var ex=a.Orders.Skip(1).First();
   Check(ex.OrderAction==NinjaTrader.Cbi.OrderAction.Sell,"exit is a Sell");
   Check(ex.Quantity<=2,"the exit must not exceed the 2 lots actually filled (that would reverse the account), got "+ex.Quantity);
   Check(latest==null||!latest.Locked,"a part-filled entry followed by an exit is normal and must not lock; "+(latest==null?"":latest.Reason));}}
 static void PartialEntryFillThenCancelledRemainderThenExitClosesTheFilledPart(){var l=Acc("pf2 lead");var a=Acc("pf2 a");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry 4");Fill(a,2);Drain(e);
   var o=a.Orders[0];o.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(o);Drain(e);
   Check(latest==null||!latest.Locked,"a cancelled remainder after a partial fill is not a divergence by itself; "+(latest==null?"":latest.Reason));
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Wait(()=>a.Submits==2,"exit for the filled 2");Drain(e);
   Check(a.Orders[1].Quantity==2,"exit sized to the 2 filled lots, got "+a.Orders[1].Quantity);}}
 static void PartialEntryFillThenRemainderFillsLaterEndsFullyOwned(){var l=Acc("pf3 lead");var a=Acc("pf3 a");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry 4");Fill(a,1);Drain(e);Fill(a,3);Drain(e);Fill(a,4);Drain(e);
   Check(a.Orders[0].OrderState==NinjaTrader.Cbi.OrderState.Filled,"fixture: filled");
   a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=4,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});e.Poll();Drain(e);
   Check(latest!=null&&!latest.Locked,"three cumulative partial fills adding up to the requested 4 do not lock; "+(latest==null?"":latest.Reason));
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=4,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",4));Wait(()=>a.Submits==2,"exit");Check(a.Orders[1].Quantity==4,"exit sized 4, got "+a.Orders[1].Quantity);}}
 static void PartialFillShortfallNeverMakesUpTheMissingLots(){var l=Acc("pf4 lead");var a=Acc("pf4 a");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry 4");Fill(a,2);Drain(e);
   var o=a.Orders[0];o.Filled=2;o.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(o);Drain(e);
   Thread.Sleep(300);e.Poll();Drain(e);
   Check(a.Submits==1,"the copier must never place a make-up order for the missing 2 lots");
   Check(latest!=null&&latest.Locked,"a terminal quantity shortfall locks for manual review (no makeup / chase)");}}
 // ---- Per-account Flat. A user Flatten of ONE follower that the provider then confirms flat (Position 0, nothing working, quiet for longer than the position-lag grace)
 // must leave that account unlocked, off and re-followable, must not touch the other follower, and must not leave the session undetachable.
 static CopierEngine ArmTwo(NinjaTrader.Cbi.Account l,NinjaTrader.Cbi.Account a,NinjaTrader.Cbi.Account b,Dictionary<string,AccountTelemetry> tele,List<string> log=null){
  var e=new CopierEngine(s=>{if(log!=null)lock(log)log.Add(s);},t=>{lock(tele)tele[t.Name]=t;},(att,s)=>{},(n,r)=>{});
  e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm two");return e;}
 static void BothFilled(CopierEngine e,NinjaTrader.Cbi.Account l,NinjaTrader.Cbi.Account a,NinjaTrader.Cbi.Account b,int qty){
  l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",qty));Wait(()=>a.Submits==1&&b.Submits==1,"both entries copied");Drain(e);
  foreach(var f in new[]{a,b})Fill(f,qty);Drain(e);
  l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=qty,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});}
 static void FlatOneFollowerConfirmedFlatLeavesItUnlockedAndOtherUntouched(){var l=Acc("flat1 lead");var a=Acc("flat1 a");var b=Acc("flat1 b");var tele=new Dictionary<string,AccountTelemetry>();
  var e=ArmTwo(l,a,b,tele);
  try{BothFilled(e,l,a,b,2);
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"A flatten requested");Drain(e);
   Check(b.Flattens==0,"B must not be flattened by A's Flat");
   Thread.Sleep(3600);e.Poll();Drain(e);e.Poll();Drain(e);
   lock(tele){Check(!tele["flat1 a"].Locked,"A was flattened by the user and the provider confirms flat: A must not be locked; reason: "+tele["flat1 a"].Reason);
    Check(!tele["flat1 a"].Following,"A is off after Flat (explicit re-follow required)");
    Check(!tele["flat1 b"].Locked,"B must not be locked by A's Flat");}
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Wait(()=>b.Submits==2,"B still copies the leader exit");Drain(e);
   Check(a.Submits==1,"A gets nothing more after its Flat");
  }finally{e.Dispose();}}
 static void FlatOneFollowerThenSessionCanStopAndAccountCanBeRefollowed(){var l=Acc("flat2 lead");var a=Acc("flat2 a");var b=Acc("flat2 b");var tele=new Dictionary<string,AccountTelemetry>();
  var e=ArmTwo(l,a,b,tele);
  try{BothFilled(e,l,a,b,1);
   // B exits normally (copied exit filled), A is flattened by hand: afterwards the whole session is flat and must be detachable.
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"A flatten");Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1));Wait(()=>b.Submits==2,"B exit");Drain(e);var xb=b.Orders.Last();xb.Filled=1;xb.OrderState=NinjaTrader.Cbi.OrderState.Filled;b.Positions.Clear();b.Emit(xb);Drain(e);
   Thread.Sleep(3600);e.Poll();Drain(e);e.Poll();Drain(e);
   lock(tele)Check(!tele["flat2 a"].Locked&&!tele["flat2 b"].Locked,"nobody locked after a normal exit plus a user Flat; A: "+tele["flat2 a"].Reason+"; B: "+tele["flat2 b"].Reason);
   l.Positions.Clear();
   e.SetFollowing(a.Name,true);Drain(e);
   lock(tele)Check(tele["flat2 a"].Following,"A can be re-followed once confirmed flat");
   e.StopFlat();Thread.Sleep(300);Drain(e);
   Check(!e.Attached,"Stop must detach a session whose accounts are all confirmed flat (it used to stay attached forever after a Flatten)");
  }finally{e.Dispose();}}
 static void FlatThatIsNotConfirmedStaysLockedAndNeverAutoRetries(){var l=Acc("flat3 lead");var a=Acc("flat3 a");var b=Acc("flat3 b");var tele=new Dictionary<string,AccountTelemetry>();
  var e=ArmTwo(l,a,b,tele);var oldTimeout=CopierEngine.FlattenConfirmTimeout;
  try{BothFilled(e,l,a,b,2);
   a.NoopFlatten=true;                                        // provider accepts the call but nothing closes: position stays 2
   CopierEngine.FlattenConfirmTimeout=TimeSpan.FromSeconds(2);
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"A flatten");Drain(e);
   e.Poll();Drain(e);
   lock(tele)Check(!tele["flat3 a"].Locked,"a Flat that is merely slow must NOT lock inside the confirmation window (real NT needs a few hundred ms)");
   Thread.Sleep(2300);e.Poll();Drain(e);
   lock(tele){Check(tele["flat3 a"].Locked,"an unconfirmed Flat must lock A for manual review after the window; reason: "+tele["flat3 a"].Reason);Check(!tele["flat3 b"].Locked,"B untouched");}
   Thread.Sleep(300);e.Poll();Drain(e);
   Check(a.Flattens==1&&b.Flattens==0,"never retried automatically; B never flattened");
  }finally{CopierEngine.FlattenConfirmTimeout=oldTimeout;e.Dispose();}}
 static void FlatOneFollowerLeavesOtherFollowerCopyingNewEntries(){var l=Acc("flat4 lead");var a=Acc("flat4 a");var b=Acc("flat4 b");var tele=new Dictionary<string,AccountTelemetry>();
  var e=ArmTwo(l,a,b,tele);
  try{BothFilled(e,l,a,b,1);
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"A flatten");Drain(e);
   Check(e.EntriesArmed,"flattening ONE follower must not pause the whole session");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1));Wait(()=>b.Submits==2,"B copies the leader exit while A is flattening");
   Check(a.Submits==1,"A is excluded while flattening");
  }finally{e.Dispose();}}
 static void FlatOfTheLeaderStillBlocksEveryNewCopy(){var l=Acc("flat5 lead");var a=Acc("flat5 a");var b=Acc("flat5 b");var tele=new Dictionary<string,AccountTelemetry>();
  var e=ArmTwo(l,a,b,tele);
  try{e.Flatten(new[]{l},inst,e.Mode,true);Drain(e);
   Check(!e.EntriesArmed,"a scope containing the leader keeps the old rule: entries blocked");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Drain(e);Thread.Sleep(150);
   Check(a.Submits==0&&b.Submits==0,"no copies while the leader is being flattened");
  }finally{e.Dispose();}}

 // ---- Real NinjaTrader 8.1.8.3, 11 followers (2026-10-14): CreateOrder fires an Initialized callback with a client GUID BEFORE Submit.
 // A leader OCO TP/SL then locked every follower ("frontier changed ... NOT sent" + "identity transition ambiguous") and no protection was sent.
 static void RealCreateCallbackStillSendsOcoBracket(){
  var l=Acc("rc lead");var a=Acc("rc follow");a.RealCreate=true;AccountTelemetry latest=null;var messages=new List<string>();
  using(var e=new CopierEngine(x=>{lock(messages)messages.Add(x);},t=>latest=t,(x,y)=>{},(x,y)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Drain(e);
   var entry=a.Orders[0];entry.Filled=1;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);Drain(e);
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"rc bracket",1,110));Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"rc bracket",1);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.LimitPrice=0;stop.StopPrice=90;l.Emit(stop);Drain(e);e.Poll();Drain(e);
   string log;lock(messages)log=string.Join(" | ",messages);
   Check(!latest.Locked,"real-NT create callback must not lock the follower: "+latest.Reason+" || "+log);
   Check(a.Submits==3,"entry + TP + SL all submitted; got "+a.Submits+" || "+log);
   Check(a.Orders.Count(x=>x.OrderType==NinjaTrader.Cbi.OrderType.Limit&&x.OrderState==NinjaTrader.Cbi.OrderState.Working)==1&&a.Orders.Count(x=>x.OrderType==NinjaTrader.Cbi.OrderType.StopMarket&&x.OrderState==NinjaTrader.Cbi.OrderState.Working)==1,"one working TP and one working SL");
   Check(UnprotectedNow(e)==0,"the held lot is protected");
  }
 }
 // A legitimate stale-frontier refusal (leader callback between authorization and send) must retry cleanly: the unsent wrapper's client GUID is discarded with it.
 static void RealCreateRefusedSubmitRetriesWithoutIdentityLock(){
  var l=Acc("rcr lead");var a=Acc("rcr follow");a.RealCreate=true;AccountTelemetry latest=null;var messages=new List<string>();
  using(var e=new CopierEngine(x=>{lock(messages)messages.Add(x);},t=>latest=t,(x,y)=>{},(x,y)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Drain(e);
   var entry=a.Orders[0];entry.Filled=1;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);Drain(e);
   var dispatcher=FollowerOf(e).Dispatcher;var entered=new ManualResetEvent(false);var release=new ManualResetEvent(false);
   dispatcher.Post(()=>{entered.Set();release.WaitOne();});Check(entered.WaitOne(3000),"provider queue barrier");
   var tp=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"rcr bracket",1,110);l.Emit(tp);
   var worker=(SerialWorker)typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var applied=new ManualResetEvent(false);worker.Post(()=>applied.Set());Check(applied.WaitOne(3000),"authorization queued");
   tp.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(tp); // leader ACK lands between authorization and send
   release.Set();Drain(e);e.Poll();Drain(e);
   string log;lock(messages)log=string.Join(" | ",messages);
   Check(log.Contains("frontier changed before submit authorization"),"precondition: the stale authorization was refused once || "+log);
   Check(!latest.Locked,"retry after a refused, never-sent wrapper must not lock: "+latest.Reason);
   Check(a.Submits==2&&a.Orders.Count(x=>x.OrderType==NinjaTrader.Cbi.OrderType.Limit&&x.OrderState==NinjaTrader.Cbi.OrderState.Working)==1,"TP sent exactly once after the refusal; submits="+a.Submits);
  }
 }
 static void RealCreateForeignInitializedOrderStillLocks(){
  var l=Acc("rcf lead");var a=Acc("rcf follow");a.RealCreate=true;AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Drain(e);Check(!latest.Locked,"precondition: own create callback does not lock");
   var manual=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Limit,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,99,0,"","SyntheticManual",DateTime.MaxValue,null);Drain(e);
   Check(latest.Locked&&latest.Reason.Contains("Unknown follower order activity"),"a foreign Initialized order is unknown activity and locks at its own callback, not only at a later poll; got "+latest.Reason);
  }
 }
 // Real NT 2026-10-14: after a follower connection drops and returns, NinjaTrader rebuilds today's FILLED history as NEW Order objects (same order id).
 // They are the same history captured at Start, not unknown activity: they must not lock the account or block Stop when flat.
 static void ReconnectRebuiltHistoryIsNotUnknownActivity(){
  var l=Acc("rh lead");var a=Acc("rh follow");AccountTelemetry latest=null;
  var old=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","",DateTime.MaxValue,null);
  old.OrderId="695407360320";old.Filled=1;old.OrderState=NinjaTrader.Cbi.OrderState.Filled;lock(a.Orders)a.Orders.Add(old);
  using(var e=Arm(l,a,t=>latest=t)){
   a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;e.Poll();Drain(e);
   lock(a.Orders)a.Orders.Clear();
   var rebuilt=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","",DateTime.MaxValue,null);
   rebuilt.OrderId="695407360320";rebuilt.Filled=1;rebuilt.OrderState=NinjaTrader.Cbi.OrderState.Filled;lock(a.Orders)a.Orders.Add(rebuilt);
   a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Connected;a.Emit(rebuilt);Drain(e);e.Poll();Drain(e);
   Check(latest.Locked&&latest.Reason.StartsWith("Disconnected"),"the disconnect latch itself stays: "+latest.Reason);
   Check(!latest.Reason.Contains("Unknown follower order"),"rebuilt history is not unknown activity: "+latest.Reason);
   e.StopFlat();Drain(e);Wait(()=>!e.Attached,"stop when flat after a reconnect");
  }
 }
 // The guard stays: a NEW filled order with an id never seen before still locks after a reconnect.
 static void ReconnectNewFilledOrderStillLocks(){
  var l=Acc("rn lead");var a=Acc("rn follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   var fresh=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","",DateTime.MaxValue,null);
   fresh.OrderId="695407369999";fresh.Filled=1;fresh.OrderState=NinjaTrader.Cbi.OrderState.Filled;lock(a.Orders)a.Orders.Add(fresh);a.Emit(fresh);Drain(e);e.Poll();Drain(e);
   Check(latest.Locked&&latest.Reason.Contains("Unknown follower order"),"an unseen filled order id is still unknown activity: "+(latest==null?"":latest.Reason));
  }
 }
 // Only TERMINAL history is matched by id: a rebuilt WORKING order with a history id is live and still locks.
 static void ReconnectWorkingOrderWithHistoryIdStillLocks(){
  var l=Acc("rw lead");var a=Acc("rw follow");AccountTelemetry latest=null;
  var old=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","",DateTime.MaxValue,null);
  old.OrderId="695407360555";old.Filled=1;old.OrderState=NinjaTrader.Cbi.OrderState.Filled;lock(a.Orders)a.Orders.Add(old);
  using(var e=Arm(l,a,t=>latest=t)){
   var live=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Limit,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,99,0,"","",DateTime.MaxValue,null);
   live.OrderId="695407360555";live.OrderState=NinjaTrader.Cbi.OrderState.Working;lock(a.Orders)a.Orders.Add(live);a.Emit(live);Drain(e);
   Check(latest.Locked&&latest.Reason.Contains("Unknown follower order"),"a working order is never history, whatever its id: "+(latest==null?"":latest.Reason));
  }
 }
 // Real NT 2026-10-14: an account locked for a real reason (here a rejected protective stop, 1 lot unprotected) and then flattened by the user with
 // provider-confirmed flat evidence must not keep the whole session undetachable. The latch itself stays (no auto-unlock, no re-follow).
 static void ConfirmedFlatAfterLockAllowsStopButKeepsLatch(){
  var l=Acc("lockflat lead");var a=Acc("lockflat follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry copied");Fill(a,2);Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"bracket",2);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=95;l.Emit(stop);
   Wait(()=>a.Submits==2,"protective stop copied");
   var rejected=a.Orders[1];rejected.OrderState=NinjaTrader.Cbi.OrderState.Rejected;a.Emit(rejected);Drain(e);
   Wait(()=>latest!=null&&latest.Locked,"rejected stop locks");
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"user flat");Drain(e);
   foreach(var o in a.Orders.ToArray())if(!NinjaTrader.Cbi.Order.IsTerminalState(o.OrderState)){o.OrderState=NinjaTrader.Cbi.OrderState.Filled;o.Filled=o.Quantity;a.Emit(o);}Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Drain(e); lock(l.Positions)l.Positions.Clear();
   Thread.Sleep(3600);e.Poll();Drain(e);e.Poll();Drain(e);
   Check(latest.Locked,"the risk latch stays locked after a confirmed flat: "+latest.Reason);
   e.StopFlat();Drain(e);Wait(()=>!e.Attached,"Stop after a confirmed flat of a locked account");
   Check(a.Flattens==1,"never retried");
  }
 }
 // Guard: an UNCONFIRMED flat (provider never shows flat) still blocks Stop.
 static void UnconfirmedFlatAfterLockStillBlocksStop(){
  var l=Acc("lockflat2 lead");var a=Acc("lockflat2 follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry copied");Fill(a,2);Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"bracket",2);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=95;l.Emit(stop);
   Wait(()=>a.Submits==2,"protective stop copied");
   var rejected=a.Orders[1];rejected.OrderState=NinjaTrader.Cbi.OrderState.Rejected;a.Emit(rejected);Drain(e);
   a.NoopFlatten=true;e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"user flat");Drain(e);
   Thread.Sleep(3600);e.Poll();Drain(e);
   e.StopFlat();Drain(e);Thread.Sleep(300);Drain(e);
   Check(e.Attached,"position still open: Stop must stay refused");
  }
 }
 // Guard: the user Flat returns but a foreign WORKING order is still on the account: not clean, so the hold stays and Stop stays refused.
 static void FlatWithForeignWorkingOrderStillBlocksStop(){
  var l=Acc("lockflat3 lead");var a=Acc("lockflat3 follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   var foreign=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Limit,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,90,0,"","",DateTime.MaxValue,null);
   foreign.OrderId="695407361234";foreign.OrderState=NinjaTrader.Cbi.OrderState.Working;lock(a.Orders)a.Orders.Add(foreign);a.Emit(foreign);Drain(e);
   Wait(()=>latest!=null&&latest.Locked,"foreign working order locks");
   a.NoopFlatten=true;e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"user flat");Drain(e);
   Thread.Sleep(3600);e.Poll();Drain(e);e.Poll();Drain(e);
   e.StopFlat();Drain(e);Thread.Sleep(300);Drain(e);
   Check(e.Attached,"a working order is still on the account: Stop must stay refused");
  }
 }
 // Real NT 2026-10-14 (user request): Target hit only locked new entries and left the position open. Per-account opt-in FlatOnLimit:
 // when Target or Daily loss latches, that account (only) gets ONE Flatten request, never retried; the other follower keeps copying.
 static CopierEngine ArmLimit(NinjaTrader.Cbi.Account l,NinjaTrader.Cbi.Account a,NinjaTrader.Cbi.Account b,RiskSettings sa,Dictionary<string,AccountTelemetry> tele){
  var e=new CopierEngine(s=>{},t=>{lock(tele)tele[t.Name]=t;},(attached,s)=>{},(n,r)=>{});
  e.Start(l,inst,new[]{Tuple.Create(a,sa,new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10},new RiskLatch())});Wait(()=>e.EntriesArmed,"limit arm");return e;}
 static void LimitHit(bool loss,bool flatOnLimit,out NinjaTrader.Cbi.Account a,out NinjaTrader.Cbi.Account b,out CopierEngine e,out Dictionary<string,AccountTelemetry> tele){
  var l=Acc("lim lead "+loss+flatOnLimit);a=Acc("lim a "+loss+flatOnLimit);b=Acc("lim b "+loss+flatOnLimit);tele=new Dictionary<string,AccountTelemetry>();
  e=ArmLimit(l,a,b,new RiskSettings{MaxContracts=10,Target=loss?0:10,Loss=loss?10:0,FlatOnLimit=flatOnLimit},tele);
  BothFilled(e,l,a,b,1);
  a.Pnl=loss?-25:25;e.Poll();Drain(e);Thread.Sleep(100);Drain(e);
 }
 static void TargetHitWithFlatOnLimitFlattensThatAccountOnce(){
  NinjaTrader.Cbi.Account a,b;CopierEngine e;Dictionary<string,AccountTelemetry> tele;LimitHit(false,true,out a,out b,out e,out tele);
  using(e){
   Wait(()=>a.Flattens==1,"target hit requests one flatten for that account");
   lock(tele)Check(tele[a.Name].Locked&&tele[a.Name].Reason.StartsWith("Target hit"),"latched Target hit: "+tele[a.Name].Reason);
   Check(b.Flattens==0,"the other follower is not flattened");
   e.Poll();Drain(e);Thread.Sleep(150);e.Poll();Drain(e);
   Check(a.Flattens==1,"never repeated on later polls");
  }
 }
 static void DailyLossWithFlatOnLimitFlattensThatAccountOnce(){
  NinjaTrader.Cbi.Account a,b;CopierEngine e;Dictionary<string,AccountTelemetry> tele;LimitHit(true,true,out a,out b,out e,out tele);
  using(e){Wait(()=>a.Flattens==1,"daily loss requests one flatten");Check(b.Flattens==0,"other untouched");e.Poll();Drain(e);Check(a.Flattens==1,"once");}
 }
 static void LimitHitWithoutOptInNeverFlattens(){
  NinjaTrader.Cbi.Account a,b;CopierEngine e;Dictionary<string,AccountTelemetry> tele;LimitHit(false,false,out a,out b,out e,out tele);
  using(e){Thread.Sleep(200);e.Poll();Drain(e);lock(tele)Check(tele[a.Name].Locked,"still latched");Check(a.Flattens==0,"default: lock only, no flatten");}
 }
 // Only Target / Daily loss trigger it: a disconnect lock with the opt-in on must NOT flatten (no catch-up, no autonomous action on uncertain state).
 static void FlatOnLimitIgnoresOtherLockReasons(){
  var l=Acc("lim disc lead");var a=Acc("lim disc a");var b=Acc("lim disc b");var tele=new Dictionary<string,AccountTelemetry>();
  using(var e=ArmLimit(l,a,b,new RiskSettings{MaxContracts=10,Target=10,FlatOnLimit=true},tele)){
   BothFilled(e,l,a,b,1);
   a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;e.Poll();Drain(e);Thread.Sleep(150);e.Poll();Drain(e);
   lock(tele)Check(tele[a.Name].Locked,"disconnect locks");Check(a.Flattens==0,"a disconnect never auto-flattens");
  }
 }
 // A thrown auto-flatten is never retried and leaves the account locked for manual review.
 static void FlatOnLimitThrownFlattenIsNotRetried(){
  var l=Acc("lim throw lead");var a=Acc("lim throw a");var b=Acc("lim throw b");var tele=new Dictionary<string,AccountTelemetry>();
  using(var e=ArmLimit(l,a,b,new RiskSettings{MaxContracts=10,Target=10,FlatOnLimit=true},tele)){
   BothFilled(e,l,a,b,1);a.ThrowFlatten=true;
   a.Pnl=25;e.Poll();Drain(e);Thread.Sleep(150);e.Poll();Drain(e);Thread.Sleep(150);e.Poll();Drain(e);
   lock(tele)Check(tele[a.Name].Locked,"still locked");
   Check(a.Positions.Count==1,"position untouched by any retry");
  }
 }
 // Review 2026-10-14 DEFECT 1: a REJECTED order from today's history, rebuilt after a reconnect, must not lock the account (it is the same history).
 static void ReconnectRebuiltRejectedHistoryDoesNotLock(){
  var l=Acc("rr lead");var a=Acc("rr follow");AccountTelemetry latest=null;
  var old=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","",DateTime.MaxValue,null);
  old.OrderId="695407360777";old.OrderState=NinjaTrader.Cbi.OrderState.Rejected;lock(a.Orders)a.Orders.Add(old);
  using(var e=Arm(l,a,t=>latest=t)){
   lock(a.Orders)a.Orders.Clear();
   var rebuilt=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","",DateTime.MaxValue,null);
   rebuilt.OrderId="695407360777";rebuilt.OrderState=NinjaTrader.Cbi.OrderState.Rejected;lock(a.Orders)a.Orders.Add(rebuilt);a.Emit(rebuilt);Drain(e);e.Poll();Drain(e);
   Check(latest==null||!latest.Locked,"rebuilt rejected history must not lock: "+(latest==null?"":latest.Reason));
  }
 }
 // Review DEFECT 2: history is matched by id AND by its captured terminal state and filled quantity. Same id with MORE fills is new exposure.
 static void ReconnectSameIdWithDifferentFillStillLocks(){
  var l=Acc("rf lead");var a=Acc("rf follow");AccountTelemetry latest=null;
  var old=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Limit,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,3,90,0,"","",DateTime.MaxValue,null);
  old.OrderId="695407360888";old.Filled=0;old.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;lock(a.Orders)a.Orders.Add(old);
  using(var e=Arm(l,a,t=>latest=t)){
   lock(a.Orders)a.Orders.Clear();
   var rebuilt=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Limit,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,3,90,0,"","",DateTime.MaxValue,null);
   rebuilt.OrderId="695407360888";rebuilt.Filled=2;rebuilt.OrderState=NinjaTrader.Cbi.OrderState.Filled;lock(a.Orders)a.Orders.Add(rebuilt);a.Emit(rebuilt);Drain(e);e.Poll();Drain(e);
   Check(latest!=null&&latest.Locked&&latest.Reason.Contains("Unknown follower order"),"same id but different state / fills is not history: "+(latest==null?"":latest.Reason));
  }
 }
 // Review 2026-10-14 (task 0): a never-sent copier ghost (KTC>, Initialized, 0 filled) is inert; it must not block an explicit re-follow forever.
 static void NeverSentGhostDoesNotBlockRefollow(){var l=Acc("ghostre lead");var a=Acc("ghostre follow");AccountTelemetry latest=null;
  var g=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","KTC>ghost3",DateTime.MaxValue,null);
  g.OrderState=NinjaTrader.Cbi.OrderState.Initialized;
  ((List<NinjaTrader.Cbi.Order>)typeof(NinjaTrader.Cbi.Account).GetField("orders",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(a)).Add(g);
  using(var e=Arm(l,a,t=>latest=t)){
   e.SetFollowing(a.Name,false);Drain(e);Check(latest!=null&&!latest.Following,"OFF");
   e.SetFollowing(a.Name,true);Drain(e);Check(latest.Following&&!latest.Locked,"re-follow allowed with only an inert ghost: following="+latest.Following+" locked="+latest.Locked);
  }}
 // The ghost stops being inert the moment it is no longer Initialized/unfilled: a ghost that went Working blocks re-follow (and locks as unknown).
 static void GhostThatWentWorkingStillBlocksRefollow(){var l=Acc("ghostwk lead");var a=Acc("ghostwk follow");AccountTelemetry latest=null;
  var g=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Limit,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,90,0,"","KTC>ghost4",DateTime.MaxValue,null);
  g.OrderState=NinjaTrader.Cbi.OrderState.Initialized;
  ((List<NinjaTrader.Cbi.Order>)typeof(NinjaTrader.Cbi.Account).GetField("orders",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(a)).Add(g);
  using(var e=Arm(l,a,t=>latest=t)){
   e.SetFollowing(a.Name,false);Drain(e);
   g.OrderState=NinjaTrader.Cbi.OrderState.Working;
   e.SetFollowing(a.Name,true);Drain(e);Check(latest!=null&&!latest.Following,"a working ex-ghost blocks re-follow");
  }}
 // Abandon path: an inert ghost must not refuse abandonment; a ghost that went Working must (the abandon path has no Clean() backstop, so this pins the Inert scope).
 static void FlattenAbandonGhost(bool working,out bool abandoned,out bool refusedLine){refusedLine=false;var l=Acc("abg lead "+working);var a=Acc("abg follow "+working);abandoned=false;
  var g=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Sell,NinjaTrader.Cbi.OrderType.Limit,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,120,0,"","KTC>ghost5",DateTime.MaxValue,null);
  g.OrderState=NinjaTrader.Cbi.OrderState.Initialized;
  ((List<NinjaTrader.Cbi.Order>)typeof(NinjaTrader.Cbi.Account).GetField("orders",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(a)).Add(g);
  var logs=new List<string>();var e=new CopierEngine(s=>{lock(logs)logs.Add(s);},t=>{},(at,s)=>{},(n,r)=>{});e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
  using(e){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");
   var copied=a.Orders.First(o=>o!=g);copied.Filled=2;copied.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(copied);Drain(e);
   a.NoopFlatten=true;e.Flatten(new[]{a},inst,e.Mode);Drain(e);e.Poll();Drain(e);
   if(working)g.OrderState=NinjaTrader.Cbi.OrderState.Working;
   e.AcknowledgeFlattenAbandoned(a.Name);Drain(e);
   if(Environment.GetEnvironmentVariable("KTC_DUMP")=="1")lock(logs)foreach(var x in logs)Console.WriteLine("LOG "+x);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"after abandon"));Drain(e);
   abandoned=a.Submits==2;lock(logs)refusedLine=logs.Any(x=>x.Contains("flatten abandonment refused"));}}
 static void FlattenAbandonIgnoresInertGhost(){bool ok,refused;FlattenAbandonGhost(false,out ok,out refused);Check(ok&&!refused,"inert ghost must not refuse abandonment");}
 static void FlattenAbandonRefusedWhenGhostWentWorking(){bool ok,refused;FlattenAbandonGhost(true,out ok,out refused);Check(!ok&&refused,"a working ex-ghost must be refused by the abandonment check itself (refused line="+refused+")");}
 // Review T2 DEFECT 3: ConfirmFlat must not record a never-sent KTC> ghost as terminal history; if that object is later submitted and fills, it is unknown exposure.
 static void ConfirmFlatDoesNotTurnGhostIntoHistory(){
  var l=Acc("cfg lead");var a=Acc("cfg follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry copied");Fill(a,2);Drain(e);
   var g=a.CreateOrder(inst,NinjaTrader.Cbi.OrderAction.Buy,NinjaTrader.Cbi.OrderType.Market,NinjaTrader.Cbi.OrderEntry.Manual,NinjaTrader.Cbi.TimeInForce.Day,1,0,0,"","KTC>ghost6",DateTime.MaxValue,null);
   g.OrderState=NinjaTrader.Cbi.OrderState.Initialized;
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"user flat");Drain(e);
   // the ghost appears after the flatten request (a failed/never-sent wrapper), so the fake Flatten cannot cancel it
   ((List<NinjaTrader.Cbi.Order>)typeof(NinjaTrader.Cbi.Account).GetField("orders",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(a)).Add(g);FollowerOf(e).PreSessionGhost.Add(g);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Drain(e); lock(l.Positions)l.Positions.Clear();
   Thread.Sleep(3600);e.Poll();Drain(e);e.Poll();Drain(e);
   Check(latest!=null&&!latest.Locked,"confirmed flat, unlocked: "+(latest==null?"":latest.Reason));
   g.OrderState=NinjaTrader.Cbi.OrderState.Filled;g.Filled=1;a.Emit(g);Drain(e);e.Poll();Drain(e);
   Check(latest.Locked&&latest.Reason.Contains("Unknown follower order"),"a ghost that fills after ConfirmFlat is unknown exposure: "+latest.Reason);
  }
 }
 // Review T2 DEFECT 4: once a confirmed flat clears the open-evidence hold, its old evidence reason is no longer shown; the latch reason stays.
 static void ConfirmFlatClearsShownEvidenceReasonButKeepsLatch(){
  var l=Acc("cfr lead");var a=Acc("cfr follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry copied");Fill(a,2);Drain(e);
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"bracket",2);stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.StopPrice=95;l.Emit(stop);
   Wait(()=>a.Submits==2,"protective stop copied");
   var rejected=a.Orders[1];rejected.OrderState=NinjaTrader.Cbi.OrderState.Rejected;a.Emit(rejected);Drain(e);
   Wait(()=>latest!=null&&latest.Locked,"rejected stop locks");
   var ff=FollowerOf(e);Check(!string.IsNullOrEmpty(ff.EvidenceReason),"open evidence recorded");
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"user flat");Drain(e);
   foreach(var o in a.Orders.ToArray())if(!NinjaTrader.Cbi.Order.IsTerminalState(o.OrderState)){o.OrderState=NinjaTrader.Cbi.OrderState.Filled;o.Filled=o.Quantity;a.Emit(o);}Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Drain(e); lock(l.Positions)l.Positions.Clear();
   Thread.Sleep(3600);e.Poll();Drain(e);e.Poll();Drain(e);
   Check(latest.Locked,"latch kept");
   Check(string.IsNullOrEmpty(ff.EvidenceReason)&&latest.Reason==ff.Latch.Reason,"after a confirmed flat only the latch reason is shown: shown="+latest.Reason+" latch="+ff.Latch.Reason);
  }
 }
 // Rival 1.7.1.0 lesson (Flatten never repeated): a second Flatten for an account whose Flatten is still unconfirmed must NOT reach the provider.
 // On real NT a second Account.Flatten while the first close is in flight can close the same lots twice = reverse position.
 static void SecondFlattenWhileFirstUnconfirmedIsNotSent(){var l=Acc("dbl lead");var a=Acc("dbl follow");var b=Acc("dbl other");var logs=new List<string>();
  var e=new CopierEngine(s=>{lock(logs)logs.Add(s);},t=>{},(at,s)=>{},(n,r)=>{});
  e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch()),Tuple.Create(b,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
  using(e){BothFilled(e,l,a,b,2);
   a.NoopFlatten=true;e.Flatten(new[]{a},inst,e.Mode);Drain(e);Check(a.Flattens==1,"first flatten sent");
   e.Flatten(new[]{a},inst,e.Mode);Drain(e);
   Check(a.Flattens==1,"second flatten for the same unconfirmed account is not sent: "+a.Flattens);
   lock(logs)Check(logs.Any(x=>x.Contains("already in progress")),"the refusal is logged");
   b.NoopFlatten=true;e.Flatten(new[]{a,b},inst,e.Mode);Drain(e);
   Check(a.Flattens==1&&b.Flattens==1,"a mixed scope still flattens the account not yet flattening, never the pending one: a="+a.Flattens+" b="+b.Flattens);
  }}
 // After a confirmed flat the account is no longer Flattening: a later explicit Flatten is a new request and is sent.
 static void FlattenAfterConfirmedFlatIsSentAgain(){var l=Acc("dbl2 lead");var a=Acc("dbl2 follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry copied");Fill(a,2);Drain(e);
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"first flat");Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Drain(e);lock(l.Positions)l.Positions.Clear();
   Thread.Sleep(3600);e.Poll();Drain(e);e.Poll();Drain(e);
   e.Flatten(new[]{a},inst,e.Mode);Drain(e);
   Check(a.Flattens==2,"a new Flatten after a confirmed flat is sent: "+a.Flattens);
  }}
 // Rival 1.7.1.0 lesson (OCO leftover on a flat follower): TP filled, the sibling stop cancel is never acknowledged, the follower is flat with a live stop.
 // A fill of that stop opens a NEW position. The lock must name it plainly so the user cancels it by hand; the copier does not retry the cancel.
 static void LiveExitOnFlatFollowerIsNamedInTheLock(){var l=Acc("lex lead");var a=Acc("lex follow");AccountTelemetry latest=null;
  var keep=CopierEngine.LiveExitOnFlatGrace;CopierEngine.LiveExitOnFlatGrace=TimeSpan.FromMilliseconds(400);
  try{var e=new CopierEngine(s=>{},t=>latest=t,(at,s)=>{},(n,r)=>{});e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
  using(e){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Wait(()=>a.Submits==1,"entry");Fill(a,1);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var tp=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"ocoL",1);tp.OrderType=NinjaTrader.Cbi.OrderType.Limit;tp.LimitPrice=120;tp.OrderId="l-tp";l.Emit(tp);Wait(()=>a.Submits==2,"tp");
   var sl=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"ocoL",1);sl.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;sl.StopPrice=90;sl.LimitPrice=0;sl.OrderId="l-sl";l.Emit(sl);Wait(()=>a.Submits==3,"sl");
   var ftp=a.Orders[1];var fsl=a.Orders[2];ftp.OrderState=NinjaTrader.Cbi.OrderState.Working;fsl.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(ftp);a.Emit(fsl);Drain(e);
   a.AsyncCancel=true;
   ftp.Filled=1;ftp.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(ftp);Drain(e);a.Positions.Clear();
   for(int i=0;i<4;i++){Thread.Sleep(300);e.Poll();Drain(e);}
   Check(fsl.OrderState==NinjaTrader.Cbi.OrderState.Working,"precondition: the stop is still live on the provider");
   Check(latest!=null&&latest.Locked&&latest.Reason.Contains("still working on a FLAT account"),"lock names the live exit on a flat account: "+(latest==null?"":latest.Reason));
   Check(a.Cancels==1,"the cancel is never retried: "+a.Cancels);
  }}finally{CopierEngine.LiveExitOnFlatGrace=keep;}}
 // Guard: the normal path (sibling cancel acknowledged at once) never raises it.
 static void AckedOcoSiblingCancelRaisesNoFlatExitWarning(){var l=Acc("lex2 lead");var a=Acc("lex2 follow");AccountTelemetry latest=null;
  var keep=CopierEngine.LiveExitOnFlatGrace;CopierEngine.LiveExitOnFlatGrace=TimeSpan.FromMilliseconds(400);
  try{var e=new CopierEngine(s=>{},t=>latest=t,(at,s)=>{},(n,r)=>{});e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
  using(e){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Wait(()=>a.Submits==1,"entry");Fill(a,1);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var tp=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"ocoM",1);tp.OrderType=NinjaTrader.Cbi.OrderType.Limit;tp.LimitPrice=120;tp.OrderId="m-tp";l.Emit(tp);Wait(()=>a.Submits==2,"tp");
   var sl=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"ocoM",1);sl.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;sl.StopPrice=90;sl.LimitPrice=0;sl.OrderId="m-sl";l.Emit(sl);Wait(()=>a.Submits==3,"sl");
   var ftp=a.Orders[1];var fsl=a.Orders[2];ftp.OrderState=NinjaTrader.Cbi.OrderState.Working;fsl.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(ftp);a.Emit(fsl);Drain(e);
   ftp.Filled=1;ftp.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(ftp);Drain(e);a.Positions.Clear();
   for(int i=0;i<4;i++){Thread.Sleep(300);e.Poll();Drain(e);}
   Check(fsl.OrderState==NinjaTrader.Cbi.OrderState.Cancelled,"precondition: sibling cancelled");
   Check(latest==null||latest.Reason==null||!latest.Reason.Contains("still working on a FLAT account"),"no false warning: "+(latest==null?"":latest.Reason));
  }}finally{CopierEngine.LiveExitOnFlatGrace=keep;}}
 // Grace: a sibling cancel that is acknowledged a moment later (normal provider latency) never raises the flat-exit lock text.
 static void SlowButAckedSiblingCancelWithinGraceRaisesNoFlatExitWarning(){var l=Acc("lex3 lead");var a=Acc("lex3 follow");AccountTelemetry latest=null;
  var keep=CopierEngine.LiveExitOnFlatGrace;CopierEngine.LiveExitOnFlatGrace=TimeSpan.FromSeconds(5);
  try{var e=new CopierEngine(s=>{},t=>latest=t,(at,s)=>{},(n,r)=>{});e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
  using(e){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Wait(()=>a.Submits==1,"entry");Fill(a,1);Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var tp=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"ocoN",1);tp.OrderType=NinjaTrader.Cbi.OrderType.Limit;tp.LimitPrice=120;tp.OrderId="n-tp";l.Emit(tp);Wait(()=>a.Submits==2,"tp");
   var sl=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"ocoN",1);sl.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;sl.StopPrice=90;sl.LimitPrice=0;sl.OrderId="n-sl";l.Emit(sl);Wait(()=>a.Submits==3,"sl");
   var ftp=a.Orders[1];var fsl=a.Orders[2];ftp.OrderState=NinjaTrader.Cbi.OrderState.Working;fsl.OrderState=NinjaTrader.Cbi.OrderState.Working;a.Emit(ftp);a.Emit(fsl);Drain(e);
   a.AsyncCancel=true;
   ftp.Filled=1;ftp.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(ftp);Drain(e);a.Positions.Clear();
   for(int i=0;i<3;i++){Thread.Sleep(200);e.Poll();Drain(e);}
   Check(latest==null||latest.Reason==null||!latest.Reason.Contains("still working on a FLAT account"),"no flat-exit text inside the grace: "+(latest==null?"":latest.Reason));
   fsl.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(fsl);Drain(e);
   Thread.Sleep(5200);e.Poll();Drain(e);
   Check(latest==null||latest.Reason==null||!latest.Reason.Contains("still working on a FLAT account"),"acked cancel never raises it later: "+(latest==null?"":latest.Reason));
  }}finally{CopierEngine.LiveExitOnFlatGrace=keep;}}
 static EngineAccount FollowerOf(CopierEngine e){var fl=(System.Collections.IEnumerable)typeof(CopierEngine).GetField("followerView",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);foreach(EngineAccount x in fl)return x;return null;}
 // ---- Cases from the independent review of the exit-wait change and the follower-only Flat (each reproduced RED first).
 static void WaitingExitIsNotSubmittedWhileThatAccountIsFlattening(){var l=Acc("rvA lead");var a=Acc("rvA a");var tele=new Dictionary<string,AccountTelemetry>();
  var e=new CopierEngine(m=>{},t=>{lock(tele)tele[t.Name]=t;},(att,m)=>{},(n,r)=>{});
  try{e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==1,"entry copied (still unfilled for the follower)");Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var ex=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2);ex.OrderId="rvA-exit";l.Emit(ex);Drain(e);
   Check(a.Submits==1,"fixture: the exit is waiting for closable exposure (entry not filled yet)");
   a.NoopFlatten=true;e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"flatten sent");Drain(e);
   Fill(a,2);Drain(e);                                         // entry fill arrives while the Flatten is in flight: the waiting exit could now be sent
   ex.OrderState=NinjaTrader.Cbi.OrderState.Working;ex.LimitPrice=101;l.Emit(ex);Drain(e);   // leader modifies the exit: this used to re-run Submit for the waiting link
   Check(a.Submits==1,"a leader order update must not send a reducing order to an account that is being flattened (two closes can reverse it); submits="+a.Submits);
  }finally{e.Dispose();}}
 static void ExitIgnoredAsNothingToCloseThenBrokerCancelledEntryFillsLateLocks(){var l=Acc("rvC lead");var a=Acc("rvC a");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==1,"entry");
   var o=a.Orders[0];o.Filled=0;o.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(o);Drain(e);   // broker cancels (not the leader): link.Cancelled stays false
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Drain(e);
   Check(a.Submits==1,"fixture: the exit had nothing to close and was ignored");Check(latest==null||!latest.Locked,"fixture: ignoring it does not lock");
   o.Filled=1;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(o);Drain(e);   // a fill that was already in flight arrives late
   Check(latest!=null&&latest.Locked,"a late entry fill AFTER an exit was ignored leaves a position with no exit: the account must lock (fail closed)");
   Check(latest.Reason.Contains("UNPROTECTED"),"the lock text says how many lots have no exit; got: "+latest.Reason);
   Check(a.Submits==1,"the copier never creates the missing exit itself");}}
 // Real NT 2026-10-21 (Sim101 -> Lucid): a flat follower ignored a leader exit as "nothing to close"; the leader's NEXT entry was copied and its fill
 // locked the follower as if it were a late fill of an older entry. Only entries sent before the ignored exit may lock.
 static void IgnoredExitThenNewEntryFillDoesNotLock(){var l=Acc("ign new lead");var a=Acc("ign new a");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Drain(e);
   Check(a.Submits==0,"fixture: the follower is flat, so the leader exit is ignored");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==1,"the next leader entry is copied");
   Fill(a,2);Drain(e);
   Check(latest==null||!latest.Locked,"a fill of an entry copied AFTER the ignored exit must not lock; got: "+(latest==null?"":latest.Reason));}}
 static void ExitIgnoredAfterOffThenLateEntryFillLocks(){var l=Acc("rvB lead");var a=Acc("rvB a");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==1,"entry");
   a.AsyncCancel=true;e.SetFollowing(a.Name,false);Drain(e);   // OFF: cancellation requested, order still working at the broker
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",2));Drain(e);Check(a.Submits==1,"fixture: exit ignored");
   Fill(a,2);Drain(e);                                       // the cancel lost the race: the entry filled anyway
   Check(latest!=null&&latest.Locked,"entry filled after OFF and after the exit was ignored: the account must lock, not sit unprotected silently");
   Check(a.Submits==1,"no automatic exit");}}
 static void LateEntryFillAfterConfirmedFlatLocksAndLedgerIsNotTrusted(){var l=Acc("flat6 lead");var a=Acc("flat6 a");var b=Acc("flat6 b");var tele=new Dictionary<string,AccountTelemetry>();
  var e=ArmTwo(l,a,b,tele);
  try{l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Wait(()=>a.Submits==1&&b.Submits==1,"entries");
   // A never got its fill before the user pressed Flat (Flatten cancels the working order in the fake); confirmed flat after the quiet period.
   Fill(b,2);Drain(e);
   e.Flatten(new[]{a},inst,e.Mode);Wait(()=>a.Flattens==1,"flat A");Drain(e);Thread.Sleep(3600);e.Poll();Drain(e);e.Poll();Drain(e);
   lock(tele)Check(!tele["flat6 a"].Locked,"fixture: A confirmed flat and unlocked");
   var o=a.Orders[0];o.Filled=2;o.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions.Clear();a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(o);Drain(e);e.Poll();Drain(e);
   lock(tele)Check(tele["flat6 a"].Locked,"a fill that arrives after the account was confirmed flat is real exposure: lock; reason: "+tele["flat6 a"].Reason);
   Check(a.Submits==1,"nothing is sent to A automatically");
  }finally{e.Dispose();}}
 static void ExitFillBeforePositionUpdateDoesNotLock(){var l=Acc("exitlag lead");var a=Acc("exitlag follow");AccountTelemetry latest=null;
  using(var e=Arm(l,a,t=>latest=t)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"exitlag close"));Wait(()=>a.Submits==2,"exit");Drain(e);
   var close=a.Orders[1];close.Filled=2;close.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(close);Drain(e);e.Poll();Drain(e);
   Check(latest!=null&&!latest.Locked,"exit fill seen before the Position update must not lock the follower (lag, not unknown exposure)");
   var fv=(System.Collections.IEnumerable)typeof(CopierEngine).GetField("followerView",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var f=fv.Cast<object>().Single();
   var fld=f.GetType().GetField("LastFillUtc");Check(fld!=null,"LastFillUtc exists");fld.SetValue(f,DateTime.UtcNow.AddSeconds(-30));e.Poll();Drain(e);
   Check(latest.Locked,"the same divergence persisting beyond the grace period still locks");}}
 static void AmbiguousIdKeepsFillEvidence(){var l=Acc("amb id lead");var a=Acc("amb id follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);var order=a.Orders[0];order.OrderId="known-id";a.Emit(order);Drain(e);order.OrderId="changed-id";order.Filled=2;order.OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Emit(order);Drain(e);var dict=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);var link=dict.Values.Single().Single();Check(link.ObservedFilled==2&&link.ExecutionEvidence.Any(x=>x.Filled==2),"identity divergence must not discard captured fill evidence");Check(!e.CanClose()&&link.Follower.Latch.Locked,"ambiguous identity denies detach and locks");}}
 static void FlattenThrowMayHaveAccepted(){var l=Acc("throw accepted lead");var a=Acc("throw accepted follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);a.ThrowFlatten=true;a.FlattenWorkingBeforeThrow=true;e.Flatten(new[]{a},inst,e.Mode);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"no duplicate exit"));Drain(e);Check(a.Submits==1,"Flatten exception may follow provider acceptance; no extra exit before explicit recovery");e.AcknowledgeFlattenAbandoned(a.Name);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"still blocked"));Drain(e);Check(a.Submits==1,"unknown working flatten forbids abandonment");}}
 static void CancelledLateFillManualRecovery(){var l=Acc("late cancel lead");var a=Acc("late cancel follow");AccountTelemetry latest=null;using(var e=Arm(l,a,t=>latest=t)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Wait(()=>a.Submits==1,"entry");Fill(a,2);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"stop",4));Wait(()=>a.Submits==2,"exit");a.Orders[1].OrderState=NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(a.Orders[1]);Drain(e);a.Orders[0].Filled=4;a.Orders[0].OrderState=NinjaTrader.Cbi.OrderState.Filled;a.Positions[0].Quantity=4;a.Emit(a.Orders[0]);Drain(e);e.Poll();Drain(e);Check(a.Submits==2&&a.Orders[1].OrderState==NinjaTrader.Cbi.OrderState.Cancelled,"no unsafe autonomous stop recreation");Check(latest.Locked&&!latest.Following&&(latest.Reason.Contains("uncovered")||latest.Reason.Contains("manual")),"uncovered exposure reported honestly for manual recovery");}}
 static void ReplacementReservationsCountOnce(){var l=Acc("reservation replace lead");var a=Acc("reservation replace follow");using(var e=new CopierEngine(s=>{},t=>{},(b,s)=>{},(n,r)=>{})){e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=4},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",3));Drain(e);var original=a.Orders[0];original.OrderId="partial-id";original.Filled=2;original.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(original);Drain(e);var replacement=a.CreateOrder(inst,original.OrderAction,original.OrderType,original.OrderEntry,original.TimeInForce,3,100,0,original.Oco,original.Name,original.Gtd,null);replacement.OrderId=original.OrderId;replacement.Filled=2;replacement.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Orders.Add(replacement);a.Emit(replacement);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Drain(e);Check(a.Submits==2,"replacement wrappers reserve same provider order only once");}}
 static void InFlightCannotDetach(){var l=Acc("close flight lead");var a=Acc("close flight follow");a.SubmitEntered=new ManualResetEvent(false);a.SubmitRelease=new ManualResetEvent(false);using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Check(a.SubmitEntered.WaitOne(3000),"submit in flight");try{Check(!e.CanClose(),"authorized broker work blocks detach even absent Orders and Positions");}finally{a.SubmitRelease.Set();}Drain(e);}}
 static void StopLedgerSafety(){var l=Acc("stop ledger lead");var a=Acc("stop ledger follow");using(var e=Arm(l,a)){l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"entry");Fill(a,2,false);Drain(e);Check(!e.CanClose(),"owned execution blocks close before Position catches up");e.StopFlat();Drain(e);Check(e.Attached&&!e.EntriesArmed,"Stop retains attached ledger");e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});Drain(e);Check(!e.EntriesArmed,"restart denied");}}

 static NinjaTrader.Cbi.Account ProvAcc(string name,NinjaTrader.Cbi.Provider p){var x=Acc(name);x.Provider=p;return x;}
 static CopierEngine ArmDry(NinjaTrader.Cbi.Account l,NinjaTrader.Cbi.Account a,List<string> log){var e=new CopierEngine(s=>{lock(log)log.Add(s);},t=>{},(attached,s)=>{},(n,r)=>{});e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())},new ExecutionMode(true));Wait(()=>e.EntriesArmed,"arm");return e;}
 static void DryRunSendsNothingButLogsTheDecision(){
  var l=ProvAcc("dry lead",NinjaTrader.Cbi.Provider.Simulator);var a=ProvAcc("dry follow",NinjaTrader.Cbi.Provider.Simulator);var log=new List<string>();
  using(var e=ArmDry(l,a,log)){
   e.SetFollowing(a.Name,true);Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));
   Wait(()=>{lock(log)return log.Any(x=>x.StartsWith("DRY RUN"));},"dry run decision is logged");Drain(e);
   Check(a.Creates==0&&a.Submits==0&&a.SubmitAttempts==0,"dry run must not create or submit orders");
   lock(log)Check(log.Any(x=>x.Contains("dry follow")&&x.Contains("Buy")),"log names the follower and the action it WOULD have sent");
   Check(!log.Any(x=>x.StartsWith("COPY ")),"dry run never logs a real COPY");
   e.Flatten(new[]{a},inst,e.Mode);Drain(e);
   Check(a.Flattens==0,"dry run must not call Account.Flatten");
   lock(log)Check(log.Any(x=>x.StartsWith("DRY RUN")&&x.Contains("Flatten")),"flatten is logged as a dry run");
  }
 }
 static void DryRunOffStillSends(){
  var l=ProvAcc("wet lead",NinjaTrader.Cbi.Provider.Simulator);var a=ProvAcc("wet follow",NinjaTrader.Cbi.Provider.Simulator);var log=new List<string>();
  var e=new CopierEngine(s=>{lock(log)log.Add(s);},t=>{},(attached,s)=>{},(n,r)=>{});
  using(e){
   Check(!e.DryRun,"dry run is off by default");
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
   e.SetFollowing(a.Name,true);Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"normal copy still sent");
   Check(!log.Any(x=>x.StartsWith("DRY RUN")),"no dry-run text when the mode is off");
  }
 }
 // Real NT 2026-10-14: in a dry run the follower never holds a position, so the leader's exit waited 10 s for exposure and LOCKED every follower,
 // and Stop then refused until NinjaTrader was restarted. A rehearsal must log the exit decision, never lock, and allow Stop when flat.
 static void DryRunLeaderExitNeitherLocksNorBlocksStop(){
  var l=ProvAcc("dryx lead",NinjaTrader.Cbi.Provider.Simulator);var a=ProvAcc("dryx follow",NinjaTrader.Cbi.Provider.Simulator);var log=new List<string>();AccountTelemetry latest=null;
  var e=new CopierEngine(s=>{lock(log)log.Add(s);},t=>latest=t,(x,s)=>{},(n,r)=>{});
  using(e){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())},new ExecutionMode(true));Wait(()=>e.EntriesArmed,"arm");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1));Drain(e);
   l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
   var exit=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);exit.OrderType=NinjaTrader.Cbi.OrderType.Market;exit.LimitPrice=0;l.Emit(exit);Drain(e);
   // past the 10 s exposure wait
   var dict=(Dictionary<string,List<CopyLink>>)typeof(CopierEngine).GetField("links",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   foreach(var link in dict.Values.SelectMany(v=>v))link.WaitingSince=DateTime.UtcNow.AddSeconds(-11);
   e.Poll();Drain(e);
   Check(latest!=null&&!latest.Locked&&!log.Any(x=>x.Contains("would lock")),"dry-run exit must not lock: "+(latest==null?"":latest.Reason));
   Check(a.Creates==0&&a.Submits==0&&a.SubmitAttempts==0&&a.Changes==0&&a.CancelAttempts==0&&a.Flattens==0,"still nothing sent");
   lock(log)Check(log.Count(x=>x=="DRY RUN would send to dryx follow: Submit Sell 1 Market")==1&&!log.Any(x=>x.Contains("nothing to close")),"one exit preview without live drop");
   Check(dict.Values.SelectMany(v=>v).All(x=>!x.Waiting&&!x.Follower.ExitDroppedNothingToClose),"no delayed exit or live drop state");
   lock(l.Positions)l.Positions.Clear(); // the leader's own exit filled
   e.StopFlat();Drain(e);Wait(()=>!e.Attached,"stop after a dry run");
  }
 }
 static void StandardBuildCopiesAndFlattens(){
  foreach(var p in new[]{NinjaTrader.Cbi.Provider.Simulator,NinjaTrader.Cbi.Provider.Playback,NinjaTrader.Cbi.Provider.Live}){
   var l=ProvAcc("standard lead "+p,p);var a=ProvAcc("standard follow "+p,p);
   using(var e=Arm(l,a)){
    Check(e.Attached&&e.EntriesArmed,"Start attaches and arms for "+p);
    e.SetFollowing(a.Name,true);Drain(e);
    l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>a.Submits==1,"follower copy submitted for "+p);
    Fill(a,2);Drain(e);
    e.Flatten(new[]{a},inst,e.Mode);Drain(e);
    Check(a.Flattens==1,"Flatten reaches a "+p+" account");
   }}
 }
 static void NullArgumentsRefusedWithoutThrowing(){
  var sim=ProvAcc("null sim",NinjaTrader.Cbi.Provider.Simulator);
  using(var e=new CopierEngine(s=>{},t=>{},(b,s)=>{},(n,r)=>{})){
   e.Start(null,inst,new[]{Tuple.Create(sim,new RiskSettings{MaxContracts=10},new RiskLatch())});Drain(e);Check(!e.Attached,"null leader refused");
   e.Start(sim,inst,null);Drain(e);Check(!e.Attached,"null follower list refused");
   e.Start(sim,inst,new Tuple<NinjaTrader.Cbi.Account,RiskSettings,RiskLatch>[]{Tuple.Create((NinjaTrader.Cbi.Account)null,new RiskSettings{MaxContracts=10},new RiskLatch())});Drain(e);Check(!e.Attached,"null follower account refused");
   e.Flatten(null,inst,e.Mode);e.Flatten(new NinjaTrader.Cbi.Account[]{null},inst,e.Mode);Drain(e);Check(sim.Flattens==0,"null flatten scope refused");
  }
 }

 static void ConnectionChangesAfterStartFollowerNotSubmitted(){
  var l=ProvAcc("flip f lead",NinjaTrader.Cbi.Provider.Simulator);var a=ProvAcc("flip f follow",NinjaTrader.Cbi.Provider.Simulator);
  using(var e=Arm(l,a)){
   e.SetFollowing(a.Name,true);Drain(e);
   a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);
   Check(a.Submits==0,"engine must not submit to an account that is disconnected at submit time (Submits="+a.Submits+")");
  }
 }
 static void ConnectionChangesAfterStartLeaderNotCopied(){
  var l=ProvAcc("flip l lead",NinjaTrader.Cbi.Provider.Simulator);var a=ProvAcc("flip l follow",NinjaTrader.Cbi.Provider.Simulator);
  using(var e=Arm(l,a)){
   e.SetFollowing(a.Name,true);Drain(e);
   l.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);
   Check(a.Submits==0,"leader disconnected after Start: follower copy should stop (Submits="+a.Submits+")");
  }
 }
 static void FlattenWithoutSessionAndNullInstrument(){
  var sim=ProvAcc("nullinst sim",NinjaTrader.Cbi.Provider.Simulator);
  using(var e=new CopierEngine(s=>{},t=>{},(b,s)=>{},(n,r)=>{})){
   e.Flatten(new[]{sim},null,e.Mode);Drain(e);
   Check(sim.Flattens==0,"null instrument must not reach account.Flatten");
   e.Flatten(new[]{sim},inst,e.Mode);Drain(e);
   Check(sim.Flattens==1,"a Simulator account can still be flattened with a real instrument and no session");
  }
 }
 // The scope that was VERIFIED must be the scope that is USED: a second enumeration of the follower list may not smuggle in a Live account.
 static IEnumerable<Tuple<NinjaTrader.Cbi.Account,RiskSettings,RiskLatch>> Lazy(NinjaTrader.Cbi.Account first,NinjaTrader.Cbi.Account second,int[] calls){
  calls[0]++;
  yield return Tuple.Create(calls[0]==1?first:second,new RiskSettings{MaxContracts=10},new RiskLatch());
 }
 static void StartEnumeratesFollowersOnce(){
  var l=ProvAcc("lazy lead",NinjaTrader.Cbi.Provider.Simulator);var simF=ProvAcc("lazy sim f",NinjaTrader.Cbi.Provider.Simulator);var liveF=ProvAcc("lazy live f",NinjaTrader.Cbi.Provider.Live);
  var calls=new[]{0};
  using(var e=new CopierEngine(s=>{},t=>{},(b,s)=>{},(n,r)=>{})){
   e.Start(l,inst,Lazy(simF,liveF,calls));Drain(e);
   Check(calls[0]==1,"followers enumerated "+calls[0]+" times; the verified list must be the used list");
   Check(e.Attached,"first (Sim) enumeration is a legal scope and attaches");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);
   Check(liveF.Submits==0,"a Live account smuggled in by a second enumeration is never submitted to");
  }
 }

 // ---- Added after independent review of PR #17/#18/#19 (reviewer-written regression cases).
 static T Fld<T>(object o,string n){return (T)o.GetType().GetField(n,System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Public).GetValue(o);}
 static void Pump(CopierEngine e){var w=Fld<SerialWorker>(e,"worker");var d=new ManualResetEvent(false);Check(w.Post(()=>d.Set()),"pump post");Check(d.WaitOne(3000),"pump");}
 static void RvSetup(out NinjaTrader.Cbi.Account l,out NinjaTrader.Cbi.Account a,out CopierEngine e,out NinjaTrader.Cbi.Order stop,out NinjaTrader.Cbi.Order exit,out CopyLink link,string tag){
  l=Acc("rv leader "+tag);a=Acc("rv follower "+tag);e=Arm(l,a);
  l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);Fill(a,4);Drain(e);
  stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"rv stop "+tag,2);l.Emit(stop);Drain(e);exit=a.Orders[1];
  var links=Fld<Dictionary<string,List<CopyLink>>>(e,"links");var ex=exit;link=links.Values.SelectMany(v=>v).Single(x=>x.Order==ex);
 }
 static void RvPendingNoLeakChangeThrowsBeforeApply(){
  NinjaTrader.Cbi.Account l,a;CopierEngine e;NinjaTrader.Cbi.Order stop,exit;CopyLink link;RvSetup(out l,out a,out e,out stop,out exit,out link,"tb");
  try{a.ChangeHook=o=>{throw new InvalidOperationException("before apply");};stop.Quantity=4;l.Emit(stop);Drain(e);
   Check(link.PendingChangeQuantities.Count==0&&link.ChangesInFlight==0,"pending entry removed after provider throw before apply; count="+link.PendingChangeQuantities.Count);}
  finally{e.Dispose();}
 }
 static void RvPendingNoLeakChangeThrowsAfterApply(){
  NinjaTrader.Cbi.Account l,a;CopierEngine e;NinjaTrader.Cbi.Order stop,exit;CopyLink link;RvSetup(out l,out a,out e,out stop,out exit,out link,"ta");
  try{a.SuppressChangeAck=true;a.ThrowChangeAfterApply=true;stop.Quantity=4;l.Emit(stop);Drain(e);
   Check(link.PendingChangeQuantities.Count==0,"pending entry removed after throw after apply; count="+link.PendingChangeQuantities.Count);
   Check(link.ReservedQuantity==4,"unknown acceptance keeps reservation 4");}
  finally{e.Dispose();}
 }
 static void RvPendingNoLeakStoppedDispatcher(){
  NinjaTrader.Cbi.Account l,a;CopierEngine e;NinjaTrader.Cbi.Order stop,exit;CopyLink link;RvSetup(out l,out a,out e,out stop,out exit,out link,"sd");
  try{var fs=Fld<List<EngineAccount>>(e,"followers");fs[0].Dispatcher.Dispose();stop.Quantity=4;l.Emit(stop);Drain(e);
   Check(a.Changes==0,"stopped dispatcher: no provider Change sent");
   Check(link.PendingChangeQuantities.Count==0,"stopped dispatcher: pending entry removed; count="+link.PendingChangeQuantities.Count);
   Check(e.ProviderCallsInFlight==0,"in-flight counter not leaked");}
  finally{e.Dispose();}
 }
 static void RvPendingDuplicateValuesRemovedOnePerCompletion(){
  NinjaTrader.Cbi.Account l,a;CopierEngine e;NinjaTrader.Cbi.Order stop,exit;CopyLink link;RvSetup(out l,out a,out e,out stop,out exit,out link,"dup");
  try{a.ChangeEntered=new ManualResetEvent(false);a.ChangeRelease=new ManualResetEvent(false);
   stop.Quantity=4;l.Emit(stop);Check(a.ChangeEntered.WaitOne(3000),"first blocked");
   stop.Quantity=2;l.Emit(stop);Pump(e);stop.Quantity=4;l.Emit(stop);Pump(e);
   Check(link.PendingChangeQuantities.Count==3&&link.PendingChangeQuantities.Count(q=>q==4)==2,"4,2,4 pending; got "+string.Join(",",link.PendingChangeQuantities));
   a.ChangeRelease.Set();Drain(e);
   Check(link.PendingChangeQuantities.Count==0,"all completions remove exactly one each; left="+string.Join(",",link.PendingChangeQuantities));
   Check(exit.Quantity==4&&link.ReservedQuantity==4,"final 4/4; qty="+exit.Quantity+" res="+link.ReservedQuantity);}
  finally{if(a.ChangeRelease!=null)a.ChangeRelease.Set();e.Dispose();}
 }
 static void RvDisposeFromEngineWorkerDoesNotDeadlock(){
  var l=Acc("rv dw l");var a=Acc("rv dw a");var e=Arm(l,a);var w=Fld<SerialWorker>(e,"worker");var done=new ManualResetEvent(false);
  long ms=-1;Check(w.Post(()=>{var sw=System.Diagnostics.Stopwatch.StartNew();e.Dispose();ms=sw.ElapsedMilliseconds;done.Set();}),"post");Check(done.WaitOne(6000),"Dispose on worker returned");Check(ms>=0&&ms<1000,"Dispose on engine worker must not self-wait; ms="+ms);
  Wait(()=>!e.Attached,"detached");Check(!w.Post(()=>{}),"mailbox stopped");
 }
 static void RvConcurrentDisposeDetachesOnce(){
  var l=Acc("rv cd l");var a=Acc("rv cd a");int offs=0;
  var e=new CopierEngine(s=>{},t=>{},(att,s)=>{if(!att)Interlocked.Increment(ref offs);},(n,r)=>{});
  e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
  var bar=new Barrier(3);var ts=Enumerable.Range(0,2).Select(i=>new Thread(()=>{bar.SignalAndWait();e.Dispose();})).ToList();ts.ForEach(t=>t.Start());bar.SignalAndWait();ts.ForEach(t=>Check(t.Join(6000),"dispose joined"));
  Thread.Sleep(100);Check(!e.Attached,"detached");Check(offs==1,"stateChanged(false) exactly once; got "+offs);
 }
 static void RvStopFlatThenDisposeDetachesOnce(){
  var l=Acc("rv sd l");var a=Acc("rv sd a");int offs=0;
  var e=new CopierEngine(s=>{},t=>{},(att,s)=>{if(!att)Interlocked.Increment(ref offs);},(n,r)=>{});
  e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});Wait(()=>e.EntriesArmed,"arm");
  e.StopFlat();Wait(()=>!e.Attached,"stopflat detached");Drain(e);e.Dispose();Thread.Sleep(100);
  Check(offs==1,"Detach/FinishDetach once after StopFlat+Dispose; got "+offs);
 }
 static void RvStartImmediatelyAfterStopFlatSingleHandler(){
  var l=Acc("rv sf l");var a=Acc("rv sf a");var e=Arm(l,a);
  try{e.StopFlat();e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10,Target=100},new RiskLatch())});
   Wait(()=>e.Attached&&e.EntriesArmed,"restart armed");Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Drain(e);Thread.Sleep(100);Drain(e);
   Check(a.Submits==1,"exactly one follower submit after restart; got "+a.Submits);}
  finally{e.Dispose();}
 }
 static void RvDisposeTimeoutStillClosesAfterWorkerFrees(){
  var l=Acc("rv dt l");var a=Acc("rv dt a");var e=Arm(l,a);var w=Fld<SerialWorker>(e,"worker");
  var entered=new ManualResetEvent(false);var rel=new ManualResetEvent(false);
  try{Check(w.Post(()=>{entered.Set();rel.WaitOne(8000);}),"barrier");Check(entered.WaitOne(3000),"blocked");
   var sw=System.Diagnostics.Stopwatch.StartNew();e.Dispose();sw.Stop();Check(sw.ElapsedMilliseconds<4500,"Dispose bounded; ms="+sw.ElapsedMilliseconds);
   Check(e.Attached&&!e.EntriesArmed,"half state during timeout: attached but entries blocked");
   rel.Set();Wait(()=>!e.Attached,"queued close ran");Wait(()=>!w.Post(()=>{}),"mailbox stopped after late close");}
  finally{rel.Set();}
 }

 static void HoldWorker(CopierEngine e,out ManualResetEvent release){
  var f=typeof(CopierEngine).GetField("worker",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic);var w=(SerialWorker)f.GetValue(e);
  var entered=new ManualResetEvent(false);var rel=new ManualResetEvent(false);release=rel;
  w.Post(()=>{entered.Set();rel.WaitOne(5000);});Check(entered.WaitOne(3000),"worker held");
 }
 static void FlattenSelectedUsesFrozenScope(){
  var sim=ProvAcc("mut sim",NinjaTrader.Cbi.Provider.Simulator);var live=ProvAcc("mut live",NinjaTrader.Cbi.Provider.Live);
  using(var e=new CopierEngine(x=>{},t=>{},(b,x)=>{},(n,r)=>{})){
   ManualResetEvent rel;HoldWorker(e,out rel);
   var arr=new[]{sim};e.FlattenSelected(arr,inst,e.Mode);arr[0]=live;rel.Set();Drain(e);
   Check(sim.Flattens==1&&live.Flattens==0,"caller mutating the array after Flatten returned must not redirect the call to a Live account (live.Flattens="+live.Flattens+")");
  }
 }
 static void FlattenConnectionChangeBetweenQueueAndWorkerNoSession(){
  var sim=ProvAcc("flipq sim",NinjaTrader.Cbi.Provider.Simulator);
  using(var e=new CopierEngine(x=>{},t=>{},(b,x)=>{},(n,r)=>{})){
   ManualResetEvent rel;HoldWorker(e,out rel);
   e.Flatten(new[]{sim},inst,e.Mode);sim.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;rel.Set();Drain(e);
   Check(sim.Flattens==0,"account disconnected after the request was queued: direct (non-follower) Flatten must not be sent");
  }
 }
 static void FlattenFollowerFlipBetweenQueueAndWorker(){
  var l=ProvAcc("flipqf lead",NinjaTrader.Cbi.Provider.Simulator);var a=ProvAcc("flipqf follow",NinjaTrader.Cbi.Provider.Simulator);
  using(var e=Arm(l,a)){
   ManualResetEvent rel;HoldWorker(e,out rel);
   e.Flatten(new[]{a},inst,e.Mode);a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;rel.Set();Drain(e);
   Check(a.Flattens==0,"follower disconnected after flatten queued: not sent");
  }
 }
 static void StartConnectionChangeBetweenCallAndWorker(){
  var l=ProvAcc("flips lead",NinjaTrader.Cbi.Provider.Simulator);var a=ProvAcc("flips follow",NinjaTrader.Cbi.Provider.Simulator);
  using(var e=new CopierEngine(x=>{},t=>{},(b,x)=>{},(n,r)=>{})){
   ManualResetEvent rel;HoldWorker(e,out rel);
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=10},new RiskLatch())});a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;rel.Set();Drain(e);
   Check(!e.Attached,"follower disconnected between Start() and the worker running: must not attach");
  }
 }
 static void QueuedCancelBehindBlockedSubmitNotSentAfterFlip(){
  var l=ProvAcc("qc lead",NinjaTrader.Cbi.Provider.Simulator);var a=ProvAcc("qc follow",NinjaTrader.Cbi.Provider.Simulator);
  using(var e=Arm(l,a)){
   e.SetFollowing(a.Name,true);Drain(e);
   a.SubmitEntered=new ManualResetEvent(false);a.SubmitRelease=new ManualResetEvent(false);
   var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(o);
   Check(a.SubmitEntered.WaitOne(3000),"first submit is in flight");
   o.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(o);
   Thread.Sleep(300);
   a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;
   a.SubmitRelease.Set();Drain(e);
   Check(a.Cancels==0,"a Cancel queued behind an in-flight Submit must not be sent after the account disconnected (Cancels="+a.Cancels+")");
   Check(a.SubmitAttempts==1,"only the already-in-flight submit happened");
  }
 }
 static void DisconnectedFollowerNeverGetsCreateOrder(){
  var l=ProvAcc("co lead",NinjaTrader.Cbi.Provider.Simulator);var a=ProvAcc("co follow",NinjaTrader.Cbi.Provider.Simulator);
  using(var e=Arm(l,a)){
   e.SetFollowing(a.Name,true);Drain(e);a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);
   Check(a.Submits==0&&a.SubmitAttempts==0,"no Submit attempt at all (attempts="+a.SubmitAttempts+")");
   Check(a.Orders.Count==0,"no order wrapper in the account's order list");
  }
 }

 static void DryRunBeforeStartAndAfterStopCallsNothing(){
  var l=Acc("dry leader");var a=Acc("dry follower");int locks=0;
  using(var e=new CopierEngine(s=>{},t=>{},(b,s)=>{},(n,r)=>locks++)){
   var dry=new ExecutionMode(true);
   e.FlattenAccount(a,inst,dry);Drain(e);Check(!e.PendingFlatten&&a.Flattens==0,"no detached dispatch");
   var list=new[]{Tuple.Create(a,new RiskSettings{Target=10,FlatOnLimit=true},new RiskLatch())};
   e.Start(l,inst,list,ExecutionMode.Standard);Drain(e);e.StopFlat();Drain(e);
   e.FlattenSelected(new[]{a},inst,dry);Drain(e);Check(!e.Attached&&a.Flattens==0,"current confirmation mode");
   e.Start(l,inst,list,dry);Drain(e);Check(e.Mode==dry&&e.Snapshot.DryRun,"immutable snapshot");
   a.Pnl=100;var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(o);Drain(e);
   o.LimitPrice++;l.Emit(o);Drain(e);o.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(o);
   e.Poll();e.FlattenManagedFollowers(dry,true);e.FlattenAccount(a,inst,ExecutionMode.Standard);Drain(e);
   Check(a.Creates+a.SubmitAttempts+a.Changes+a.CancelAttempts+a.Flattens+l.Flattens+locks==0,"all broker calls and durable locks isolated");
   Check(a.Orders.Count==0&&e.Snapshot.Followers.Single().Owned==0&&!e.PendingFlatten&&e.Snapshot.Active==1,"no ghost ACK, fill, or flatten");
   e.StopFlat();Drain(e);Check(e.Snapshot.Followers.Length==0&&e.CanClose(),"detach clears session");
  }
 }
 static void FlattenManagedExcludesUnmanagedAndLeader(){
  var l=Acc("leader");var a=Acc("active");var b=Acc("unmanaged");
  using(var e=Arm(l,a)){
   e.FlattenSelected(new[]{l,a},inst,e.Mode);Drain(e);Check(l.Flattens+a.Flattens==0,"mixed leader requires opt-in");
   e.FlattenManagedFollowers(e.Mode);Drain(e);Check(a.Flattens==1&&l.Flattens+b.Flattens==0,"only session follower");
   var item=e.Snapshot.Reconciliation.Single();
   Check(item.AccountKey==a.Name&&item.InstrumentKey==inst.FullName&&item.SessionGeneration==e.SessionGeneration&&item.RequestId.Length>0&&
     item.ExecutionMode==e.Mode&&item.State==FlattenState.AwaitingEvidence,"structured pending evidence");
   Thread.Sleep(3150);e.Poll();Drain(e);Check(!e.PendingFlatten&&!e.Snapshot.Followers.Single().Following&&e.Snapshot.LastFlatten.State==FlattenState.ConfirmedFlat,"manual flat stays off");
  }
 }
 static void LeaderFlattenCannotRepeat(){
  var l=Acc("leader");var a=Acc("managed");
  using(var e=Arm(l,a)){
   e.FlattenAccount(l,inst,e.Mode,true);e.FlattenAccount(l,inst,e.Mode,true);Drain(e);
   Check(l.Flattens==1&&e.PendingFlatten&&!e.CanClose()&&!e.EntriesArmed,"one leader close");
  }
 }
 static void DetachedFlattenRetainsOwnershipUntilVerified(){
  var a=Acc("outside");
  using(var e=new CopierEngine(s=>{},t=>{},(b,s)=>{},(n,r)=>{}))
  using(var other=new CopierEngine(s=>{},t=>{},(b,s)=>{},(n,r)=>{})){
   e.FlattenAccount(a,inst,ExecutionMode.Standard);Drain(e);e.FlattenAccount(a,inst,ExecutionMode.Standard);Drain(e);
   other.FlattenAccount(a,inst,ExecutionMode.Standard);Drain(other);
   Check(a.Flattens==1&&!e.CanClose()&&!other.CanUnlock(a.Name)&&!e.CanUnlock(a.Name)&&e.RequiresReconciliation(a.Name),"duplicate and cross-window blocked");
   Thread.Sleep(3150);e.Poll();Drain(e);Check(e.CanClose()&&other.CanUnlock(a.Name)&&!e.RequiresReconciliation(a.Name),"release on evidence");
   other.FlattenAccount(a,inst,ExecutionMode.Standard);Drain(other);Check(a.Flattens==2,"new owner");
  }
 }
 static void AcknowledgementCannotOvertakeProviderCall(){
  var l=Acc("blocked leader");var a=Acc("blocked account");
  a.FlattenEntered=new ManualResetEvent(false);a.FlattenRelease=new ManualResetEvent(false);a.NoopFlatten=true;
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);
   e.FlattenAccount(a,inst,e.Mode);Check(a.FlattenEntered.WaitOne(3000),"provider entered");
   try{
    Wait(()=>e.Snapshot.Reconciliation.Length==1,"visible");
    e.AcknowledgeFlattenAbandoned(a.Name);e.AcknowledgeFlattenConfirmed(a.Name);
    ManualResetEvent release;HoldWorker(e,out release);release.Set();
    Check(e.Snapshot.Reconciliation.Single().State==FlattenState.Dispatching&&!e.CanClose(),"held in flight");
   }finally{a.FlattenRelease.Set();}
   Drain(e);Check(e.PendingFlatten,"nonzero still waiting");
  }
 }
 static void CancelThrowCannotLoop(){
  var l=Acc("leader");var a=Acc("cancel");a.ThrowCancel=true;
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);var link=ExitLink(e,a.Orders.Single());
   e.SetFollowing(a.Name,false);Drain(e);
   for(int i=0;i<8;i++){e.Poll();Drain(e);}
   Check(a.CancelAttempts==1&&link.CancellationRequested&&link.CancelState==CommandState.AcceptanceUnknown,"no cancellation retry");
   Check(link.Follower.Latch.Locked&&link.Follower.DisablePending,"unresolved remains locked");
  }
 }
 static void ChangeDispatcherRefusalReleasesCounter(){
  var l=Acc("leader");var a=Acc("refused");
  using(var e=Arm(l,a)){
   var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(o);Drain(e);
   var link=ExitLink(e,a.Orders[0]);link.Follower.Dispatcher.Dispose();
   o.LimitPrice=99;l.Emit(o);Drain(e);
   Check(a.Changes==0&&link.ChangesInFlight==0&&link.PendingChangeQuantities.Count==0&&e.ProviderCallsInFlight==0&&link.Follower.Latch.Locked,"refusal releases counters");
  }
 }
 static void QueuedSubmitVetoedAfterOff(){QueuedVeto("off");}
 static void QueuedSubmitVetoedAfterPause(){QueuedVeto("pause");}
 static void QueuedSubmitVetoedAfterDisconnect(){QueuedVeto("disconnect");}
 static void QueuedSubmitVetoedAfterAccountPause(){QueuedVeto("row");}
 static void QueuedVeto(string action){
  var l=Acc("leader");var a=Acc(action);
  a.SubmitEntered=new ManualResetEvent(false);a.SubmitRelease=new ManualResetEvent(false);
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Check(a.SubmitEntered.WaitOne(3000),"first submit");
   try{
    l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Wait(()=>e.ProviderCallsInFlight==2,"second queued");
    if(action=="off")e.SetFollowing(a.Name,false);
    if(action=="pause")e.GuardedPause();
    if(action=="row")e.PauseAccount(a.Name,true);
    if(action=="disconnect")a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;
   }finally{a.SubmitRelease.Set();}
   Drain(e);Check(a.SubmitAttempts==1,"queued entry vetoed "+action);
  }
 }
 static CopierEngine ArmFixed(NinjaTrader.Cbi.Account l,NinjaTrader.Cbi.Account a,string rounding="Floor",int fixedLots=3,int max=10){
  var e=new CopierEngine(s=>{},t=>{},(b,s)=>{},(n,r)=>{});
  var settings=new RiskSettings{SizingMode="Fixed",FixedQuantity=fixedLots,MaxContracts=max,RoundingMode=rounding};
  e.Start(l,inst,new[]{Tuple.Create(a,settings,new RiskLatch())});Drain(e);
  Check(e.EntriesArmed,"fixed session armed");return e;
 }
 static void FillAtPosition(CopierEngine e,NinjaTrader.Cbi.Order order,int signedPosition){
  var account=order.Account;
  lock(account.Positions){
   account.Positions.Clear();
   if(signedPosition!=0)account.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=Math.Abs(signedPosition),
    MarketPosition=signedPosition>0?NinjaTrader.Cbi.MarketPosition.Long:NinjaTrader.Cbi.MarketPosition.Short});
  }
  order.Filled=order.Quantity;order.OrderState=NinjaTrader.Cbi.OrderState.Filled;account.Emit(order);Drain(e);
 }
 static void FixedEntry(CopierEngine e,NinjaTrader.Cbi.Account l,NinjaTrader.Cbi.Account a,int qty,int expected){
  int leaderBefore=CopierEngine.Position(l,inst),followerBefore=CopierEngine.Position(a,inst),count=a.Submits;
  var buy=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",qty);l.Emit(buy);Drain(e);
  Check(a.Submits==count+1&&a.Orders.Last().Quantity==expected,"fixed entry size; "+Probe(a));
  FillAtPosition(e,buy,leaderBefore+qty);FillAtPosition(e,a.Orders.Last(),followerBefore+expected);
 }
 static NinjaTrader.Cbi.Order MarketSell(CopierEngine e,NinjaTrader.Cbi.Account l,int qty){
  var sell=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",qty);
  sell.OrderType=NinjaTrader.Cbi.OrderType.Market;sell.LimitPrice=0;l.Emit(sell);Drain(e);return sell;
 }
 static void FixedBracket(CopierEngine e,NinjaTrader.Cbi.Account l,string oco,int qty){
  var target=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,oco,qty,110);l.Emit(target);Drain(e);
  var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,oco,qty);
  stop.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;stop.LimitPrice=0;stop.StopPrice=95;l.Emit(stop);Drain(e);
 }
 static void FixedModePartialExitScalesProportionallyAndClosesCleanly(){
  foreach(string rounding in new[]{"Floor","Nearest","Ceiling"}){
   var l=Acc("leader");var a=Acc("fixed "+rounding);
   using(var e=ArmFixed(l,a,rounding)){
    FixedEntry(e,l,a,4,3);
    int[] cumulative=rounding=="Floor"?new[]{0,1,2,3}:rounding=="Nearest"?new[]{1,2,2,3}:new[]{1,2,3,3};
    int closed=0;
    for(int i=0;i<4;i++){
     int before=a.Submits;var sell=MarketSell(e,l,1);
     sell.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(sell);Drain(e);
     FillAtPosition(e,sell,3-i);
     int delta=cumulative[i]-closed;
     Check(a.Submits==before+delta,"one distinct exit per rounded increment "+i+"; "+Probe(a));
     if(delta>0){
      var exit=a.Orders.Last();
      Check(exit.OrderAction==NinjaTrader.Cbi.OrderAction.Sell&&exit.Quantity==delta,"proportional exit "+i+"; "+Probe(a));
      closed+=exit.Quantity;FillAtPosition(e,exit,3-closed);
     }
     var row=e.Snapshot.Followers.Single();
     Check(!row.Locked&&row.Owned==3-cumulative[i]&&(row.Owned==0||row.Following),"partial exit stays managed "+i);
    }
    Check(closed==3&&a.Positions.Count==0&&e.CanClose(),"full sequence closes exactly three lots");
   }
  }
 }
 static void FixedModeScaleInFullCloseFlattensAllFollowerLots(){
  foreach(int max in new[]{10,5}){
   var l=Acc("leader");var a=Acc("fixed");
   using(var e=ArmFixed(l,a,max:max)){
    int total=Math.Min(max,6);FixedEntry(e,l,a,2,3);FixedEntry(e,l,a,2,total-3);
    var sell=MarketSell(e,l,4);
    Check(a.Submits==3&&a.Orders.Last().Quantity==total,"close both copied entries including clamp; "+Probe(a));
    FillAtPosition(e,sell,0);FillAtPosition(e,a.Orders.Last(),0);
    Check(e.CanClose()&&e.Snapshot.Followers.Single().Owned==0&&e.Snapshot.Locked==0,"no residual exposure");
    e.Poll();Drain(e);Check(e.Snapshot.Followers.Single().TradeCycleId==2,"new cycle");
    FixedEntry(e,l,a,6,3);int before=a.Submits;var partial=MarketSell(e,l,1);
    Check(a.Submits==before,"prior cycle fills must not affect the current ratio");
    FillAtPosition(e,partial,5);var final=MarketSell(e,l,5);
    Check(a.Submits==before+1&&a.Orders.Last().Quantity==3,"last exit includes fractional remainder");
    FillAtPosition(e,final,0);FillAtPosition(e,a.Orders.Last(),0);
   }
  }
 }
 static void FixedModeScaleInPositionLevelOcoCoversAllFollowerLots(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   FixedEntry(e,l,a,2,3);FixedEntry(e,l,a,2,3);FixedBracket(e,l,"book",4);
   var exits=a.Orders.Skip(2).ToArray();
   Check(exits.Length==2&&exits.All(x=>x.Quantity==6&&x.OrderState==NinjaTrader.Cbi.OrderState.Working),"both legs protect six lots; "+Probe(a));
   Check(exits[0].Oco!=""&&exits[0].Oco==exits[1].Oco&&UnprotectedNow(e)==0,"shared coverage");
   FillAtPosition(e,exits[0],0);
   Check(a.Cancels==1&&exits[1].OrderState==NinjaTrader.Cbi.OrderState.Cancelled&&e.Snapshot.Locked==0,"only sibling retires");
  }
 }
 static void FixedModePerEntryOcoBracketsCoverEachEntry(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   FixedEntry(e,l,a,2,3);FixedEntry(e,l,a,2,3);FixedBracket(e,l,"first",2);FixedBracket(e,l,"second",2);
   var groups=a.Orders.Skip(2).GroupBy(x=>x.Oco).ToArray();
   Check(groups.Length==2&&groups.All(g=>g.Count()==2&&g.All(x=>x.Quantity==3)),"distinct 3+3 brackets; "+Probe(a));
   for(int i=0;i<2;i++)Check(ClaimEntry(ExitLink(e,groups[i].First()))==a.Orders[i],"disjoint entry ownership");
   FillAtPosition(e,groups[0].First(),3);
   Check(a.Cancels==1&&groups[1].All(x=>x.OrderState==NinjaTrader.Cbi.OrderState.Working)&&UnprotectedNow(e)==0,"second bracket remains intact");
  }
 }
 static void FixedModePreFillBracketGrowsOnlyWithCapturedLots(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);FixedBracket(e,l,"early",4);
   Check(a.Submits==1,"no exits before supported fills");
   Fill(a,1);Drain(e);
   Check(a.Submits==3&&a.Orders.Skip(1).All(x=>x.Quantity==1),"only the first captured lot is closable");
   FillAtPosition(e,a.Orders[0],3);
   Check(a.Orders.Skip(1).All(x=>x.Quantity==3)&&UnprotectedNow(e)==0&&e.Snapshot.Locked==0,"resize both legs on final fill");
  }
 }
 static void FixedModeFractionalGroupsUseExactCumulativeDemand(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a,fixedLots:1)){
   FixedEntry(e,l,a,3,1);
   for(int i=1;i<=3;i++){
    FixedBracket(e,l,"third "+i,1);
    Check(a.Submits==(i==3?3:1),"three thirds allocate one complete pair; "+Probe(a));
   }
   Check(UnprotectedNow(e)==0,"no lost lot from decimal division");
  }
 }
 static void FixedModeShortCloseUsesCapturedPartialCancellation(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   var sell=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.SellShort,"",6);l.Emit(sell);Drain(e);
   var entry=a.Orders.Single();entry.Filled=2;entry.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;
   a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Short});a.Emit(entry);Drain(e);
   sell.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;sell.Filled=2;l.Emit(sell);Drain(e);
   Check(entry.OrderState==NinjaTrader.Cbi.OrderState.Cancelled,"entry remainder cancelled");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.BuyToCover,"",1));Drain(e);
   Check(a.Submits==2&&a.Orders.Last().Quantity==1,"actual cancelled-entry fills determine short close; "+Probe(a));
  }
 }
 static void FixedModeUnmatchedExitsCannotAdoptLaterLots(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.BuyToCover,"old bracket",2));Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.BuyToCover,"",1));Drain(e);
   Check(a.Creates==0&&a.Submits==0,"flat live follower cannot close anything");
   var entry=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.SellShort,"",4);l.Emit(entry);Drain(e);
   FillAtPosition(e,entry,-4);FillAtPosition(e,a.Orders.Single(),-3);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.BuyToCover,"",1));Drain(e);
   Check(a.Submits==1&&a.Creates==1&&e.Snapshot.Locked==0,"unmatched exits do not allocate or consume later entry lots; "+Probe(a));
  }
 }
 static void RatioBracketAfterSkippedEntryCannotClaimLaterFill(){
  var l=Acc("skipped leader");var a=Acc("skipped follower");
  using(var e=new CopierEngine(x=>{},t=>{},(b,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1,CapBehavior="Skip"},new RiskLatch())});Drain(e);
   var skipped=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2);l.Emit(skipped);Drain(e);FillAtPosition(e,skipped,2);
   var stale=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"skipped bracket",1,110);l.Emit(stale);Drain(e);
   Check(a.Submits==0,"no exposure after skipped entry");
   var next=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",1);l.Emit(next);Drain(e);
   FillAtPosition(e,next,3);FillAtPosition(e,a.Orders.Single(),1);e.Poll();Drain(e);
   Check(a.Submits==1&&UnprotectedNow(e)==1,"old bracket cannot be submitted against a later entry; "+Probe(a));
   l.Emit(LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"current bracket",1,120));Drain(e);
   Check(a.Submits==2&&a.Orders.Last().LimitPrice==120&&UnprotectedNow(e)==0,"fresh bracket covers its own lot");
  }
 }
 static void MixedShortCoversShareOneExitBudget(){
  foreach(bool ticketFirst in new[]{false,true}){
   var l=Acc("short leader "+ticketFirst);var a=Acc("short follower "+ticketFirst);
   using(var e=Arm(l,a)){
    var entry=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.SellShort,"",3);l.Emit(entry);Drain(e);
    FillAtPosition(e,entry,-3);FillAtPosition(e,a.Orders.Single(),-3);
    var ticket=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2);
    var cover=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.BuyToCover,"",2);
    ticket.OrderType=cover.OrderType=NinjaTrader.Cbi.OrderType.Market;ticket.LimitPrice=cover.LimitPrice=0;
    l.Emit(ticketFirst?ticket:cover);Drain(e);l.Emit(ticketFirst?cover:ticket);Drain(e);
    Check(a.Submits==3&&a.Orders[1].Quantity==2&&a.Orders[2].Quantity==1,"independent covers cannot reverse a three-lot short; "+Probe(a));
    var second=ticketFirst?cover:ticket;second.Quantity=3;l.Emit(second);Drain(e);
    Check(a.Changes==0&&a.Cancels==0&&e.Snapshot.Locked==0,"amendments must respect both forms of short cover");
   }
  }
 }
 static void NonfiniteEquityCannotPoisonTrailingHighWater(){
  foreach(double bad in new[]{double.NaN,double.PositiveInfinity}){
   var l=Acc("trail leader "+bad);var a=Acc("trail follower "+bad);
   using(var e=new CopierEngine(x=>{},t=>{},(b,s)=>{},(n,r)=>{})){
    var settings=new RiskSettings{LocalTrail=true,TrailDistance=1000};
    e.Start(l,inst,new[]{Tuple.Create(a,settings,new RiskLatch())});Drain(e);
    a.Equity=52000;e.Poll();Drain(e);a.Equity=bad;e.Poll();Drain(e);
    var row=e.Snapshot.Followers.Single();
    Check(row.Locked&&!row.Following,"invalid telemetry must still block entries");
    Check(row.HighWater==52000,"only finite observations may update persisted high-water");
    a.Equity=50500;e.Poll();Drain(e);settings.HighWater=e.Snapshot.Followers.Single().HighWater;
    Check(settings.Valid()&&!RiskPolicy.CanUnlock(settings,0,a.Equity,true),"the last valid trailing floor survives recovery");
   }
  }
 }
 static void FixedModeScaleOutAndOcoShareRoundingRemainder(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   FixedEntry(e,l,a,4,3);
   var sell=MarketSell(e,l,2);FillAtPosition(e,sell,2);
   Check(a.Orders.Last().Quantity==1,"first two leader lots round down to one");FillAtPosition(e,a.Orders.Last(),2);
   FixedBracket(e,l,"remaining",2);
   Check(a.Submits==4&&a.Orders.Skip(2).All(x=>x.Quantity==2)&&UnprotectedNow(e)==0,"remaining bracket includes the fractional lot; "+Probe(a));
  }
 }
 static void FixedModeScaleInAfterRoundedExitProtectsRemainder(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   FixedEntry(e,l,a,4,3);var sell=MarketSell(e,l,1);FillAtPosition(e,sell,3);
   Check(a.Submits==1,"zero-lot exit retained for rounding only");
   FixedEntry(e,l,a,2,3);FixedBracket(e,l,"remaining",5);
   Check(a.Submits==4&&a.Orders.Skip(2).All(x=>x.Quantity==6)&&UnprotectedNow(e)==0,"new scale keeps prior rounding remainder; "+Probe(a));
  }
 }
 static void FixedModeMarketCloseAfterOcoFillClosesRemainder(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   FixedEntry(e,l,a,4,3);
   var target=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"first half",2,110);l.Emit(target);Drain(e);
   Check(a.Orders.Last().Quantity==1,"half-book target rounds down to one");
   FillAtPosition(e,a.Orders.Last(),2);FillAtPosition(e,target,2);
   MarketSell(e,l,2);
   Check(a.Submits==3&&a.Orders.Last().Quantity==2,"last market exit after retired group covers all remaining lots; "+Probe(a));
  }
 }
 static void FollowerTargetFirst(string oco){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   FixedEntry(e,l,a,4,3);
   var target=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,oco,2,110);l.Emit(target);Drain(e);
   Check(a.Submits==2&&a.Orders.Last().Quantity==1,"first target copies one lot");
   FillAtPosition(e,a.Orders.Last(),2);
   var market=MarketSell(e,l,2);
   Check(a.Submits==3&&a.Orders.Last().OrderType==NinjaTrader.Cbi.OrderType.Market&&a.Orders.Last().Quantity==2,
    "close both remaining lots before the leader target callback; "+Probe(a));
   FillAtPosition(e,target,2);FillAtPosition(e,market,0);
   Check(a.Submits==3&&a.Orders.Last().Quantity==2&&a.Changes==0,"delayed fill never doubles the prefix");
   FillAtPosition(e,a.Orders.Last(),0);
   var row=e.Snapshot.Followers.Single();
   Check(row.Owned==0&&row.ExitCompleted&&!row.Locked&&e.CanClose(),"follower closed exactly once");
  }
 }
 static void FixedModeFollowerTargetFillBeforeLeaderFillStillClosesRemainder(){
  FollowerTargetFirst("first half");
 }
 static void FixedModeIndependentTargetFillBeforeLeaderFillStillClosesRemainder(){
  FollowerTargetFirst("");
 }
 static void FixedModeLeaderTargetFillFirstReservesPendingFollowerLots(){
  foreach(string oco in new[]{"","first half"}){
   var l=Acc("leader");var a=Acc("fixed");
   using(var e=ArmFixed(l,a)){
    FixedEntry(e,l,a,4,3);
    var target=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,oco,2,110);l.Emit(target);Drain(e);
    var copy=a.Orders.Last();FillAtPosition(e,target,2);
    var market=MarketSell(e,l,2);
    Check(a.Submits==3&&a.Orders.Last().Quantity==2&&copy.Quantity==1&&a.CancelAttempts==0,
     "market must reserve the pending target fill; "+Probe(a));
    FillAtPosition(e,copy,2);FillAtPosition(e,market,0);
    Check(a.Orders.Last().Quantity==2&&a.Changes==0,"no increase on the delayed follower callback");
    FillAtPosition(e,a.Orders.Last(),0);
    Check(e.Snapshot.Followers.Single().Owned==0&&e.CanClose(),"no reversal");
   }
  }
 }
 static void FixedModePartialTargetFillCountsOnlyImpliedLeaderLots(){
  foreach(bool leaderFirst in new[]{false,true}){
   var l=Acc("leader "+leaderFirst);var a=Acc("fixed "+leaderFirst);
   using(var e=ArmFixed(l,a,fixedLots:5)){
    FixedEntry(e,l,a,8,5);
    var target=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"",4,110);l.Emit(target);Drain(e);
    var copy=a.Orders.Last();Check(copy.Quantity==2,"four leader lots round to two");
    Action leaderPartial=()=>{l.Positions[0].Quantity=6;target.Filled=2;target.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;l.Emit(target);Drain(e);};
    Action followerPartial=()=>{a.Positions[0].Quantity=4;copy.Filled=1;copy.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;a.Emit(copy);Drain(e);};
    if(leaderFirst)leaderPartial();else followerPartial();
    MarketSell(e,l,2);
    Check(a.Submits==3&&a.Orders.Last().Quantity==1,"partial target contributes two leader lots and one follower lot; "+Probe(a));
    if(leaderFirst)followerPartial();else leaderPartial();
    Check(a.Submits==3&&a.Orders.Last().Quantity==1&&a.CancelAttempts==0,"no double counting");
   }
  }
 }
 static void FixedModeFollowerFillBeforeLeaderFillSizesRemainingOco(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   FixedEntry(e,l,a,4,3);var market=MarketSell(e,l,2);FillAtPosition(e,a.Orders.Last(),2);
   FixedBracket(e,l,"remaining",2);
   Check(a.Submits==4&&a.Orders.Skip(2).All(x=>x.Quantity==2)&&UnprotectedNow(e)==0,"both legs immediately cover the remainder; "+Probe(a));
   FillAtPosition(e,market,2);
   Check(a.Changes==0&&a.Submits==4,"leader acknowledgement cannot add a second allocation");
  }
 }
 static void FixedModeDelayedLeaderFillWakesZeroLotMarketExit(){
  foreach(string oco in new[]{"","small"}){
   var l=Acc("leader "+oco);var a=Acc("fixed "+oco);
   using(var e=ArmFixed(l,a)){
    FixedEntry(e,l,a,4,3);
    var target=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,oco,1,110);l.Emit(target);Drain(e);
    var withdrawn=MarketSell(e,l,1);withdrawn.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(withdrawn);Drain(e);
    var active=MarketSell(e,l,1);
    Check(a.Submits==1,"neither working alternative rounds up alone");
    FillAtPosition(e,target,3);l.Emit(target);Drain(e);
    Check(a.Submits==2&&a.Orders.Last().OrderType==NinjaTrader.Cbi.OrderType.Market&&a.Orders.Last().Quantity==1,
     "delayed leader-only fill releases one rounded lot exactly once; "+Probe(a));
    Check(ExitLink(e,a.Orders.Last()).Latest.Source==active,"a cancelled zero-lot order must stay retired");
   }
  }
 }
 static void FixedModeCancelPartialProtectionKeepsCycleFollowing(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=ArmFixed(l,a)){
   FixedEntry(e,l,a,4,3);
   var target=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"",2,110);l.Emit(target);Drain(e);
   Check(a.Submits==2&&a.Orders.Last().Quantity==1,"partial target working");
   target.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(target);Drain(e);
   var row=e.Snapshot.Followers.Single();
   Check(a.Cancels==1&&row.Owned==3&&row.Unprotected==3&&!row.ExitCompleted&&row.Following&&!row.Locked,"target cancellation keeps open cycle following; "+row.Reason);
   var market=MarketSell(e,l,4);
   Check(a.Submits==3&&a.Orders.Last().Quantity==3,"cancelled target consumes no lots; "+Probe(a));
   FillAtPosition(e,market,0);FillAtPosition(e,a.Orders.Last(),0);
   Check(e.Snapshot.Followers.Single().ExitCompleted&&e.CanClose(),"completed on actual flat");
  }
 }
 static void FixedModeLostProtectionStillLocksOpenCycle(){
  foreach(string loss in new[]{"stop","full limit","unexpected","reject"}){
   var l=Acc("leader "+loss);var a=Acc("fixed "+loss);
   using(var e=ArmFixed(l,a)){
    FixedEntry(e,l,a,4,3);
    var exit=LeaderLimit(l,NinjaTrader.Cbi.OrderAction.Sell,"",loss=="full limit"?4:2,110);
    if(loss=="stop"){exit.OrderType=NinjaTrader.Cbi.OrderType.StopMarket;exit.LimitPrice=0;exit.StopPrice=95;}
    l.Emit(exit);Drain(e);
    if(loss=="unexpected"||loss=="reject"){
     var copy=a.Orders.Last();copy.OrderState=loss=="reject"?NinjaTrader.Cbi.OrderState.Rejected:NinjaTrader.Cbi.OrderState.Cancelled;a.Emit(copy);
    }else{exit.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(exit);}
    Drain(e);var row=e.Snapshot.Followers.Single();
    Check(row.Locked&&!row.Following&&!row.ExitCompleted&&row.Owned==3&&row.Unprotected==3,"lost "+loss+" locks without declaring flat");
   }
  }
 }
 static void FixedModeDryRunPartialExitsMatchLiveCumulativeScale(){
  foreach(string rounding in new[]{"Floor","Nearest","Ceiling"}){
   var l=Acc("leader "+rounding);var a=Acc("fixed preview "+rounding);var log=new List<string>();
   using(var e=new CopierEngine(s=>log.Add(s),t=>{},(b,s)=>{},(n,r)=>{})){
    var settings=new RiskSettings{SizingMode="Fixed",FixedQuantity=3,MaxContracts=10,RoundingMode=rounding};
    e.Start(l,inst,new[]{Tuple.Create(a,settings,new RiskLatch())},new ExecutionMode(true));Drain(e);
    var buy=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4);l.Emit(buy);Drain(e);FillAtPosition(e,buy,4);
    Check(log.Count(s=>s.Contains("Submit Buy 3 "))==1,"preview entry once");
    int[] cumulative=rounding=="Floor"?new[]{0,1,2,3}:rounding=="Nearest"?new[]{1,2,2,3}:new[]{1,2,3,3};
    for(int i=0;i<4;i++){
     var sell=MarketSell(e,l,1);sell.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(sell);Drain(e);FillAtPosition(e,sell,3-i);
     Check(log.Count(s=>s.Contains("Submit Sell "))==cumulative[i]&&log.Count(s=>s.Contains("Submit Sell 1 Market"))==cumulative[i],
      rounding+" cumulative preview "+i+"; "+string.Join(" | ",log));
     Check(log.Count(s=>s.StartsWith("DRY RUN")&&s.Contains("Sell")&&s.Contains("0 lots"))==i+1-cumulative[i],"zero increments explicitly skipped");
    }
    Check(e.Snapshot.Followers.Single().TradeCycleId==2,"flat preview starts a fresh cycle");
    var next=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2);l.Emit(next);Drain(e);FillAtPosition(e,next,2);
    var partial=MarketSell(e,l,1);
    Check(log.Count(s=>s.Contains("Submit Sell "))==4&&log.Last(s=>s.Contains("Submit Sell ")).Contains(rounding=="Floor"?"Submit Sell 1 Market":"Submit Sell 2 Market"),"fresh ratio for the next cycle");
    FillAtPosition(e,partial,1);
    FixedBracket(e,l,"remainder",1);
    Check(log.Count(s=>s.Contains(rounding=="Floor"?"Submit Sell 2 ":"Submit Sell 1 ")&&!s.Contains(" Market"))==2,"both OCO alternatives carry forward the independent exit remainder");
    Check(a.Creates==0&&a.SubmitAttempts==0&&a.Submits==0&&a.Changes==0&&a.CancelAttempts==0&&e.Snapshot.Followers.Single().Owned==0,"previews never create exposure");
   }
  }
 }
 static void FixedModeDryRunPreviewsOcoWithoutExposure(){
  var l=Acc("leader");var a=Acc("fixed preview");var log=new List<string>();
  using(var e=new CopierEngine(s=>log.Add(s),t=>{},(b,s)=>{},(n,r)=>{})){
   var settings=new RiskSettings{SizingMode="Fixed",FixedQuantity=3,MaxContracts=10,RoundingMode="Floor"};
   e.Start(l,inst,new[]{Tuple.Create(a,settings,new RiskLatch())},new ExecutionMode(true));Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4));Drain(e);
   FixedBracket(e,l,"first half",2);FixedBracket(e,l,"second half",2);e.Poll();Drain(e);
   Check(log.Count(s=>s.StartsWith("DRY RUN would send to fixed preview: Submit Sell 1 "))==2&&
    log.Count(s=>s.StartsWith("DRY RUN would send to fixed preview: Submit Sell 2 "))==2&&
    log.Count(s=>s.Contains("Submit Sell "))==4&&!log.Any(s=>s.Contains("nothing to close")),"each OCO pair shares its cumulative quota");
   Check(a.Creates==0&&a.SubmitAttempts==0&&a.Submits==0&&a.Changes==0&&a.CancelAttempts==0&&e.Snapshot.Locked==0,"no live calls or lock");
   e.StopFlat();Drain(e);Check(!e.Attached,"dry bracket does not block stop");
   log.Clear();
   e.Start(l,inst,new[]{Tuple.Create(a,settings,new RiskLatch())},new ExecutionMode(true));Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2));Drain(e);
   FixedBracket(e,l,"first half",2);
   Check(log.Count(s=>s.Contains("Submit Sell 3 "))==2,"same OCO id in a new session gets the full new quota");
   Check(a.Creates==0&&a.SubmitAttempts==0&&a.Submits==0&&a.Changes==0&&a.CancelAttempts==0,"restart is still a preview");
  }
 }
 static void FixedQuantityOncePerDistinctEntryAndClamp(){
  var l=Acc("leader");var a=Acc("fixed");
  using(var e=new CopierEngine(s=>{},t=>{},(b,s)=>{},(n,r)=>{})){
   var settings=new RiskSettings{SizingMode="Fixed",FixedQuantity=3,MaxContracts=5};
   e.Start(l,inst,new[]{Tuple.Create(a,settings,new RiskLatch())});Drain(e);
   var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",4);l.Emit(o);Drain(e);
   o.OrderState=NinjaTrader.Cbi.OrderState.PartFilled;
   for(int i=1;i<4;i++){o.Filled=i;l.Emit(o);Drain(e);}
   Check(a.Submits==1&&a.Changes==0&&a.Orders.Single().Quantity==3,"fixed once");
   Fill(a,1);Drain(e);l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);
   Check(a.Submits==2&&a.Orders[1].Quantity==2,"owned and pending consume cap");
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Check(a.Submits==2,"cap full");
  }
 }
 static void LeaderLedgerPinsDelayedSellAfterSkippedEntry(){
  var l=Acc("leader");var a=Acc("skipping");
  using(var e=new CopierEngine(s=>{},t=>{},(b,s)=>{},(n,r)=>{})){
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings{MaxContracts=1,CapBehavior="Skip"},new RiskLatch())});Drain(e);
   var o=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy,"",2);l.Emit(o);Drain(e);
   o.Filled=2;o.OrderState=NinjaTrader.Cbi.OrderState.Filled;l.Emit(o);Drain(e);
   var close=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"",1);l.Emit(close);Drain(e);
   close.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(close);Drain(e);
   Check(a.Submits==0&&a.Creates==0,"flat snapshot cannot turn reducing Sell into new short");
  }
 }
 static void HistoryCapBlocksNewEntriesButAllowsProtection(){
  var l=Acc("leader");var a=Acc("capped");
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);
   var tombstones=(HashSet<string>)typeof(CopierEngine).GetField("tombstones",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic).GetValue(e);
   for(int n=0;n<10000;n++)tombstones.Add("old"+n);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Check(!e.EntriesArmed&&a.Submits==1,"no entry");
   var stop=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"cap");l.Emit(stop);Drain(e);
   Check(a.Submits==2&&a.Orders[1].OrderAction==NinjaTrader.Cbi.OrderAction.Sell,"exit still managed");
  }
 }
 static void TenConsecutiveTradeCycles(){
  var l=Acc("leader");var a=Acc("follower");var oco=new HashSet<string>();
  using(var e=Arm(l,a)){
   for(int cycle=1;cycle<=10;cycle++){
    var buy=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(buy);Drain(e);
    Check(a.Submits==cycle*2-1,"entry "+cycle);
    buy.OrderState=NinjaTrader.Cbi.OrderState.Filled;buy.Filled=2;l.Emit(buy);Drain(e);
    var entry=a.Orders.Last();entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;entry.Filled=2;
    a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);Drain(e);
    Check(e.Snapshot.Unprotected==1,"unprotected until accepted");
    var sell=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"reused");l.Emit(sell);Drain(e);
    Check(a.Submits==cycle*2,"exit "+cycle);var exit=a.Orders.Last();
    sell.OrderState=NinjaTrader.Cbi.OrderState.Filled;sell.Filled=2;l.Emit(sell);Drain(e);
    Check(oco.Add(exit.Oco),"fresh OCO");exit.OrderState=NinjaTrader.Cbi.OrderState.Filled;exit.Filled=2;
    a.Positions.Clear();a.Emit(exit);Drain(e);Check(!e.Snapshot.Followers.Single().Following,"closed");
    if(cycle==1){
     e.PauseAccount(a.Name,true);e.Poll();Drain(e);Check(!e.Snapshot.Followers.Single().Following,"paused");
     e.PauseAccount(a.Name,false);l.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=1,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});
     e.Poll();Drain(e);Check(!e.Snapshot.Followers.Single().Following,"leader not flat");l.Positions.Clear();
    }
    var missed=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(missed);Drain(e);
    e.Poll();Drain(e);e.Poll();Drain(e);
    var t=e.Snapshot.Followers.Single();Check(t.TradeCycleId==cycle+1&&t.Following&&!t.Locked,"rearmed "+cycle);
    missed.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(missed);Drain(e);Check(a.Submits==cycle*2,"no catch-up");
   }
  }
 }
 static void ManualOffSurvivesExitAndOcoResetsOnRestart(){
  var l=Acc("leader");var a=Acc("follower");
  using(var e=Arm(l,a)){
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);Fill(a,2);Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"same"));Drain(e);
   e.SetFollowing(a.Name,false);Drain(e);var exit=a.Orders.Last();
   exit.OrderState=NinjaTrader.Cbi.OrderState.Filled;exit.Filled=2;a.Positions.Clear();a.Emit(exit);Drain(e);e.Poll();Drain(e);
   Check(!e.Snapshot.Followers.Single().Following,"manual OFF retained");e.StopFlat();Drain(e);
   Check(!e.Attached&&e.Snapshot.Followers.Length==0,"clean detach");
   e.Start(l,inst,new[]{Tuple.Create(a,new RiskSettings(),new RiskLatch())});Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);
   var entry=a.Orders.Last();entry.Filled=2;entry.OrderState=NinjaTrader.Cbi.OrderState.Filled;
   a.Positions.Add(new NinjaTrader.Cbi.Position{Instrument=inst,Quantity=2,MarketPosition=NinjaTrader.Cbi.MarketPosition.Long});a.Emit(entry);Drain(e);
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Sell,"same"));Drain(e);
   Check(a.Submits==4&&a.Orders.Last().Oco!=exit.Oco,"session OCO reset");
  }
 }

 static void ChangeValidationFailureReleasesCounter(){
  var l=Acc("leader");var a=Acc("validation");var release=new ManualResetEvent(false);
  using(var e=Arm(l,a)){
   var order=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);l.Emit(order);Drain(e);
   var link=ExitLink(e,a.Orders.Single());
   link.Follower.Dispatcher.Post(()=>release.WaitOne(3000));
   try{
    order.LimitPrice=104;l.Emit(order);Wait(()=>Volatile.Read(ref link.ChangesInFlight)==1,"pending amend");
    a.Connection.Status=NinjaTrader.Cbi.ConnectionStatus.Disconnected;
   }finally{release.Set();}
   Drain(e);
   Check(a.Changes==0&&link.ChangesInFlight==0&&link.PendingChangeQuantities.Count==0&&link.Follower.Latch.Locked,"send-time failure cleans up");
  }
 }
 static void ChangedConnectionObjectCannotRedirectSession(){
  var l=Acc("leader");var a=Acc("new connection");a.RealCreate=true;
  using(var e=Arm(l,a)){
   a.Connection=new NinjaTrader.Cbi.Connection();
   l.Emit(LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy));Drain(e);
   e.FlattenAccount(a,inst,e.Mode);Drain(e);
   Check(a.Creates+a.SubmitAttempts+a.Flattens==0&&e.Snapshot.Locked==1,"new connection identity requires a new session");
  }
 }
 static void TerminalLeaderOrderNeverReopensOnLateWorking(){
  var l=Acc("leader");var a=Acc("history");
  using(var e=Arm(l,a)){
   var buy=LeaderOrder(l,NinjaTrader.Cbi.OrderAction.Buy);buy.OrderId="terminal";
   buy.OrderState=NinjaTrader.Cbi.OrderState.Cancelled;l.Emit(buy);Drain(e);
   buy.OrderState=NinjaTrader.Cbi.OrderState.Working;l.Emit(buy);Drain(e);
   Check(a.Submits==0,"late Working cannot create a copy");
  }
 }
}
