// KINFX Trade Copier. Copyright (c) 2026 Kinfxhk. MIT License.
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using System.Xml.Linq;
using NinjaTrader.Cbi;
using NinjaTrader.Gui;
using NinjaTrader.Gui.Tools;
namespace NinjaTrader.NinjaScript.AddOns.Kinfx
{
    using static ControlFactory;
// BEGIN KINFX PURE
    public sealed class ExecutionMode
    {
        public readonly bool DryRun;
        public ExecutionMode(bool dryRun=false){DryRun=dryRun;}
        public static readonly ExecutionMode Standard=new ExecutionMode();
    }

    public sealed class EntryPlan
    {
        public readonly int Quantity;
        public readonly string Reason;
        public EntryPlan(int quantity,string reason=""){Quantity=quantity;Reason=reason;}
    }

    public static class SizingPolicy
    {
        internal static decimal Scale(int quantity,double ratio)
        {
            return quantity*decimal.Parse(ratio.ToString("R",CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture);
        }
        internal static decimal Round(decimal quantity,string rounding)
        {
            if(rounding=="Nearest")return decimal.Round(quantity,0,MidpointRounding.AwayFromZero);
            return rounding=="Ceiling"?decimal.Ceiling(quantity):decimal.Floor(quantity);
        }
        // Plan one distinct source order. Amendments exclude that order's own fills and reservations.
        public static EntryPlan PlanEntry(int leaderQty,CopyDefaults settings,int ownedAbs=0,int pendingEntries=0)
        {
            if(settings==null||!settings.ValidCopy()||leaderQty<=0||ownedAbs<0||pendingEntries<0)
                return new EntryPlan(0,"Invalid sizing inputs");
            decimal wanted;
            try { wanted=settings.SizingMode=="Fixed"?settings.FixedQuantity:Round(Scale(leaderQty,settings.Ratio),settings.RoundingMode); }
            catch(OverflowException){return new EntryPlan(0,"Sizing overflow");}
            if(wanted<=0)return new EntryPlan(0,"Ratio rounds to 0 lots");
            long remaining=(long)settings.MaxContracts-ownedAbs-pendingEntries;
            if(remaining<=0)return new EntryPlan(0,"No remaining capacity");
            if(wanted>remaining)return settings.CapBehavior=="Skip"
                ?new EntryPlan(0,"Over cap, entire entry skipped")
                :new EntryPlan((int)remaining,"Clamped to remaining capacity of "+remaining);
            return new EntryPlan((int)wanted);
        }
    }
    // Advisory text for settings that are legal but easy to misread. Pure: no account, engine or dispatch access.
    // Returns "" when there is nothing to say. Never blocks anything; it only informs.
    public static class SettingsAdvice
    {
        public static string For(RiskSettings s,string role,int referenceLots)
        {
            if(s==null||role=="Leader")return "";
            if(!RiskPolicy.Finite(s.Ratio)||s.Ratio<=0)return Lang.T("Ratio is not a positive number");
            var notes=new System.Collections.Generic.List<string>();
            if(s.Target<=0&&s.Loss<=0)notes.Add(Lang.T("no daily target and no daily loss limit (0 = off)"));
            else if(s.Loss<=0)notes.Add(Lang.T("no daily loss limit (0 = off)"));
            else if(s.Target<=0)notes.Add(Lang.T("no daily target (0 = off)"));
            if(referenceLots>0)
            {
                var plan=SizingPolicy.PlanEntry(referenceLots,s);
                if(plan.Reason.Length>0)notes.Add(Lang.Show(plan.Reason));
            }
            return string.Join("; ",notes);
        }
    }
    // Bulk-edit helpers: pure input grammar only. No account, engine or dispatch access.
    public static class BulkEdit
    {
        // Only explicitly checked, editable fields cross account boundaries.
        static readonly string[] Allowed={"SizingMode","Ratio","FixedQuantity","RoundingMode","MaxContracts","CapBehavior",
            "CopyAtm","AutoRefollow","Target","Loss","Floor","LocalTrail","TrailDistance","Consistency","FlatOnLimit","Group","Preset","DrawdownType"};
        public static RiskSettings Patch(RiskSettings target,RiskSettings source,IEnumerable<string> checkedFields)
        {
            var result=target.Clone();
            foreach(var key in checkedFields.Distinct())
            {
                if(!Allowed.Contains(key))throw new ArgumentException("Field cannot be bulk edited: "+key);
                var field=typeof(RiskSettings).GetField(key);
                field.SetValue(result,field.GetValue(source));
            }
            if(!result.Valid())throw new ArgumentException("Invalid account settings");
            return result;
        }
        // Accepts a plain non-negative finite decimal ("1000", "250.5", "0"). Rejects grouping commas,
        // signs other than the zero case, exponent overflow, NaN/Infinity and surrounding junk.
        public static bool TryParseAmount(string text,out double value)
        {
            value=0;
            if(text==null)return false;
            string t=text.Trim();
            if(t.Length==0)return false;
            if(!double.TryParse(t,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign|NumberStyles.AllowExponent,CultureInfo.InvariantCulture,out value))return false;
            if(double.IsNaN(value)||double.IsInfinity(value)||value<0)return false;
            if(value==0)value=0.0;
            return true;
        }
    }
    public static class RiskPolicy
    {
        public static bool Finite(double n) { return !double.IsNaN(n) && !double.IsInfinity(n); }
        public static bool CanUnlock(RiskSettings s,double pnl,double equity,bool connected)
        {
            var effective=s.Clone();if(s.LocalTrail&&s.TrailDistance>0)effective.Floor=Math.Max(s.Floor,s.HighWater-s.TrailDistance);
            return Evaluate(effective,new RiskLatch(),pnl,equity,connected)=="";
        }
        // Unlock all (one click for every locked follower): "" = this account may be unlocked; otherwise why it stays locked.
        // The same conditions as the single-account unlock: connected, the session instrument flat with no working orders,
        // and no risk limit (daily target / daily loss / drawdown floor) still reached. Never arms copying and never sends anything.
        public static string UnlockBlock(RiskSettings s,bool connected,bool clean,double pnl,double equity)
        {
            if(s==null||!s.Valid())return "Settings invalid";
            if(!connected)return "Disconnected";
            if(!clean)return "Position or working order on the instrument";
            var effective=s.Clone();if(s.LocalTrail&&s.TrailDistance>0)effective.Floor=Math.Max(s.Floor,s.HighWater-s.TrailDistance);
            string why=Evaluate(effective,new RiskLatch(),pnl,equity,true);
            return why==""?"":why=="Target hit"?"Daily target still reached":why=="Daily loss"?"Daily loss still reached":why=="Drawdown floor"?"Drawdown floor still reached":why;
        }
        public static string ConsistencyAdvice(RiskSettings s)
        {
            if(s.Consistency<=0)return Lang.T("Off");if(s.TotalProfit<=0||s.BestDay<=0)return Lang.T("History required");
            double pct=s.BestDay/s.TotalProfit*100;string pc=pct.ToString("F2",CultureInfo.InvariantCulture);return pct>s.Consistency?Lang.F("Over advisory limit: {0}%",pc):Lang.F("Within advisory limit: {0}%",pc);
        }
        public static int ChangeTotal(int current, int filled, int desired, bool exit, int closablePosition, int otherReserved, int maxContracts, bool entriesAllowed)
        {
            if(exit) return filled+CopyLedger.ExitBudget(Math.Max(0,desired-filled),Math.Max(0,closablePosition),Math.Max(0,otherReserved));
            // Any reduction is allowed even if a risk latch / pause is set. An increase needs capacity AND permission.
            if(desired<=current)return Math.Max(filled,desired);
            return entriesAllowed && (long)closablePosition+otherReserved+desired-filled<=maxContracts ? desired : current;
        }
        public static int ExitRemaining(int desiredTotal, int filled, int signedPosition)
        { return Math.Max(0, Math.Min(Math.Max(0, desiredTotal - filled), Math.Max(0, signedPosition))); }
        public static string Evaluate(RiskSettings s, RiskLatch latch, double pnl, double equity, bool connected)
        {
            string why = !s.Valid() ? "Settings invalid" : !connected ? "Disconnected" : !Finite(pnl) || !Finite(equity) ? "Telemetry invalid" :
                s.Target > 0 && pnl >= s.Target ? "Target hit" : s.Loss > 0 && pnl <= -s.Loss ? "Daily loss" :
                s.Floor > 0 && equity <= s.Floor ? "Drawdown floor" : "";
            if (why.Length > 0 && !latch.Locked) { latch.Locked = true; latch.Reason = why; }
            return latch.Locked ? latch.Reason : "";
        }
        public static bool CanEnter(RiskSettings s, RiskLatch latch, int position, int pending, int quantity)
        { return s.Valid() && !latch.Locked && quantity > 0 && (long)Math.Abs(position) + pending + quantity <= s.MaxContracts; }
        public static string TradingDay(DateTime utc, string zone, int resetHour)
        {
            DateTime local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeZoneInfo.FindSystemTimeZoneById(zone));
            return local.AddHours(-resetHour).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }
        public static int Quantity(int quantity, double ratio)
        {
            if (quantity <= 0 || !Finite(ratio) || ratio <= 0) return 0;
            try
            {
                decimal n=decimal.Floor(SizingPolicy.Scale(quantity,ratio));
                return n>0&&n<=int.MaxValue?(int)n:0;
            }
            catch(OverflowException){return 0;}
        }
    }
    public class CopyDefaults
    {
        public string SizingMode="Ratio", RoundingMode="Floor", CapBehavior="Clamp";
        public double Ratio=1.0;
        public int FixedQuantity=1, MaxContracts=10;
        public bool CopyAtm=true, AutoRefollow=true;
        public bool MirrorProtectiveOrders { get{return CopyAtm;} set{CopyAtm=value;} }
        public string OnDivergence="LockNotify";
        public bool ValidCopy()
        {
            return (SizingMode=="Ratio"||SizingMode=="Fixed")&&FixedQuantity>0&&RiskPolicy.Finite(Ratio)&&Ratio>0
                &&(RoundingMode=="Floor"||RoundingMode=="Nearest"||RoundingMode=="Ceiling")
                &&(CapBehavior=="Clamp"||CapBehavior=="Skip")&&MaxContracts>0&&DivergenceChoice.IsValid(OnDivergence);
        }
        public RiskSettings ApplyTo(RiskSettings target)
        {
            if(!ValidCopy())throw new ArgumentException("Invalid copy defaults");
            var result=target.Clone();
            foreach(var field in typeof(CopyDefaults).GetFields())field.SetValue(result,field.GetValue(this));
            return result;
        }
        public RiskSettings NewAccount(){return ApplyTo(new RiskSettings());}
    }
    public sealed class RiskSettings : CopyDefaults
    {
        public double Target, Loss, Floor, Baseline, TrailDistance, HighWater, BestDay, TotalProfit, Consistency;
        public string Alias = "", Group = "", Preset = "Custom", DrawdownType = "User defined";
        public bool BaselineSet, LocalTrail, FlatOnLimit;
        public RiskSettings Clone() { return (RiskSettings)MemberwiseClone(); }
        public bool Valid()
        {
            return new[] {Ratio,Target,Loss,Floor,Baseline,TrailDistance,HighWater,BestDay,TotalProfit,Consistency}.All(RiskPolicy.Finite)
                && Ratio > 0 && Target >= 0 && Loss >= 0 && Floor >= 0 && MaxContracts > 0 && TrailDistance >= 0 && Consistency >= 0 && Consistency <= 100
                && ValidCopy();
        }
    }
    // The dialog owns this draft; no accepted row settings change until the whole form builds.
    internal sealed class RiskSettingsDraft
    {
        RiskSettings current;
        readonly Dictionary<string,string> invalid=new Dictionary<string,string>();
        public RiskSettingsDraft(RiskSettings initial){current=initial.Clone();}
        public RiskSettings Settings {get{return current.Clone();}}
        public bool HasErrors {get{return invalid.Count!=0;}}
        public bool IsInvalid(string name){return invalid.ContainsKey(name);}
        public string Text(string name){string raw;return invalid.TryGetValue(name,out raw)?raw:SettingsStore.FieldText(typeof(RiskSettings).GetField(name).GetValue(current));}
        public bool Set(string name,string text)
        {
            var field=typeof(RiskSettings).GetField(name);if(field==null)throw new ArgumentException(Lang.T("Unknown risk field"));
            try
            {
                var value=SettingsStore.FieldValue(text,field.FieldType);
                var probe=new RiskSettings();field.SetValue(probe,value);
                if(!probe.Valid())throw new ArgumentException(Lang.T("Invalid risk value"));
                var next=current.Clone();field.SetValue(next,value);
                if(name=="Baseline")next.BaselineSet=true;
                current=next;invalid.Remove(name);return true;
            }
            catch(FormatException){}catch(OverflowException){}catch(ArgumentException){}
            invalid[name]=text??"";return false;
        }
        public void Load(RiskSettings preset){current=preset.Clone();} // Explicit template load keeps unresolved typed errors visible.
        public RiskSettings Build(bool localTrail)
        {
            if(HasErrors)throw new ArgumentException(Lang.T("Correct the highlighted risk values before Apply."));
            var next=current.Clone();next.LocalTrail=localTrail;
            if(!next.Valid())throw new ArgumentException(Lang.T("Every number must be finite; ratio / max quantity positive; monetary guards nonnegative."));
            if(next.LocalTrail&&(next.HighWater<=0||next.TrailDistance<=0))throw new ArgumentException(Lang.T("Supply positive confirmed high-water and trail distance first."));
            return next;
        }
    }
    public static class DivergenceChoice
    {
        public static bool IsValid(string value){return value=="LockNotify";}
    }
    public sealed class RiskLatch
    {
        public bool Locked;
        public string Reason = "";
    }
    public sealed class SavedAccount
    {
        public string Name = "";
        public RiskSettings Settings = new RiskSettings();
        public RiskLatch Latch = new RiskLatch();
    }
    public sealed class OcoMap
    {
        readonly Dictionary<string, string> ids = new Dictionary<string, string>();
        public string Get(string account, string leaderOco)
        {
            if (string.IsNullOrEmpty(leaderOco)) return "";
            string key = account.Length + ":" + account + leaderOco, id;
            if (!ids.TryGetValue(key, out id)) ids[key] = id = "KTC" + Guid.NewGuid().ToString("N");
            return id;
        }
    }
    public static class SettingsStore
    {
        static readonly object IoGate = new object();
        internal static string FieldText(object value)
        {
            if(!(value is double))return Convert.ToString(value,CultureInfo.InvariantCulture);
            double number=(double)value;
            // Framework's general format loses precision and its zero format loses the sign.
            return number==0&&BitConverter.DoubleToInt64Bits(number)<0?"-0":number.ToString("R",CultureInfo.InvariantCulture);
        }
        internal static object FieldValue(string text,Type type)
        {
            if(type!=typeof(double))return Convert.ChangeType(text,type,CultureInfo.InvariantCulture);
            // Float permits invariant decimals/exponents, but never grouping commas (0,125 != 125).
            double number=double.Parse(text,NumberStyles.Float,CultureInfo.InvariantCulture);
            return number==0&&text.TrimStart().StartsWith("-",StringComparison.Ordinal)?BitConverter.Int64BitsToDouble(long.MinValue):number;
        }
        static readonly string[] StateFields={"Baseline","BaselineSet","HighWater","BestDay","TotalProfit"};
        static string Section(System.Reflection.FieldInfo field)
        {
            if(field.DeclaringType==typeof(CopyDefaults))return "Copy";
            return StateFields.Contains(field.Name)?"State":"Risk";
        }
        static XElement Fields(string section,CopyDefaults value)
        {
            var fields=section=="Defaults"?typeof(CopyDefaults).GetFields():typeof(RiskSettings).GetFields().Where(f=>Section(f)==section);
            return new XElement(section,fields.Select(f=>new XAttribute(f.Name,FieldText(f.GetValue(value)))));
        }
        static XElement AccountXml(SavedAccount r)
        {
            if(!r.Settings.Valid()||string.IsNullOrWhiteSpace(r.Name))throw new InvalidDataException("Invalid account settings");
            var state=Fields("State",r.Settings);
            state.SetAttributeValue("locked",r.Latch.Locked);
            state.SetAttributeValue("reason",r.Latch.Reason??"");
            return new XElement("Account",new XAttribute("name",r.Name),Fields("Copy",r.Settings),Fields("Risk",r.Settings),state);
        }
        public static XElement ToXml(IEnumerable<SavedAccount> rows,string instrument,string zone,int resetHour,CopyDefaults defaults=null)
        {
            defaults=defaults??new CopyDefaults();
            if(!defaults.ValidCopy()||resetHour<0||resetHour>23)throw new InvalidDataException("Invalid session settings");
            var xml=new XElement("KINFX",new XAttribute("version",3),
                new XElement("Session",new XAttribute("instrument",instrument),new XAttribute("zone",zone),new XAttribute("resetHour",resetHour)),
                Fields("Defaults",defaults),rows.Select(AccountXml));
            CheckNames(xml);
            return xml;
        }
        static void CheckNames(XElement xml)
        {
            var names=xml.Elements("Account").Select(e=>(string)e.Attribute("name")).ToArray();
            if(names.Any(string.IsNullOrWhiteSpace)||names.Distinct().Count()!=names.Length)
                throw new InvalidDataException(Lang.T("Duplicate account settings"));
        }
        static XElement Required(XElement parent,string name)
        {
            if(parent.Elements(name).Count()!=1)throw new InvalidDataException("Expected one "+name);
            return parent.Element(name);
        }
        public static XElement Session(XElement xml)
        {
            int? version=xml==null?null:(int?)xml.Attribute("version");
            if(xml==null||xml.Name!="KINFX"||(version!=2&&version!=3))throw new InvalidDataException(Lang.T("Unsupported settings version"));
            return version==2?xml:Required(xml,"Session");
        }
        public static CopyDefaults ReadDefaults(XElement xml)
        {
            var value=new CopyDefaults();
            if(Session(xml)==xml)return value;
            var e=Required(xml,"Defaults");
            foreach(var field in typeof(CopyDefaults).GetFields())
            {
                var a=e.Attribute(field.Name);
                if(a==null)throw new InvalidDataException("Missing default "+field.Name);
                field.SetValue(value,FieldValue(a.Value,field.FieldType));
            }
            if(!value.ValidCopy())throw new InvalidDataException("Invalid copy defaults");
            return value;
        }
        public static List<SavedAccount> FromXml(XElement xml)
        {
            bool legacy=Session(xml)==xml;
            ReadDefaults(xml);
            CheckNames(xml);
            var result=new List<SavedAccount>();
            foreach(var e in xml.Elements("Account"))
            {
                var r=new SavedAccount{Name=(string)e.Attribute("name")};
                var state=legacy?e:Required(e,"State");
                if(legacy){r.Settings.MaxContracts=1;r.Settings.AutoRefollow=false;r.Settings.CapBehavior="Skip";}
                foreach(var field in typeof(RiskSettings).GetFields())
                {
                    if(legacy&&new[]{"SizingMode","RoundingMode","CapBehavior","FixedQuantity","OnDivergence"}.Contains(field.Name))continue;
                    var a=(legacy?e:Required(e,Section(field))).Attribute(field.Name);
                    if(a!=null)field.SetValue(r.Settings,FieldValue(a.Value,field.FieldType));
                    else if(!legacy)throw new InvalidDataException("Missing account setting "+field.Name);
                }
                if(!legacy&&state.Attribute("locked")==null)throw new InvalidDataException("Missing latch");
                r.Latch.Locked=(bool?)state.Attribute("locked")??false;
                r.Latch.Reason=(string)state.Attribute("reason")??Lang.T("Persisted lock");
                if(!r.Settings.Valid())throw new InvalidDataException(Lang.T("Invalid finite settings: ")+r.Name);
                result.Add(r);
            }
            return result;
        }
        // A failed grid commit or either failed write must veto arming.
        public static bool TryCommitAndPersist(Func<bool> commit,Action save,out string error)
        {
            error="";
            try
            {
                if(!commit()){error="Settings NOT saved: correct invalid per-account values first.";return false;}
                save();return true;
            }
            catch(Exception ex){error="PERSISTENCE ERROR — settings not saved: "+LogExport.Reason(ex);return false;}
        }
        public static Dictionary<string,string> ReadLatches(string path)
        {
            lock(IoGate)
            {
                // File.Exists also returns false on access failures. Only a missing journal is empty.
                FileStream file;
                try{file=File.OpenRead(path);}
                catch(FileNotFoundException){return new Dictionary<string,string>();}
                catch(DirectoryNotFoundException){return new Dictionary<string,string>();}
                XElement root;
                using(file)root=XElement.Load(file);
                if(root.Name!="Latches"||root.Elements().Any(e=>e.Name!="Lock"||string.IsNullOrWhiteSpace((string)e.Attribute("account"))))
                    throw new InvalidDataException(Lang.T("Invalid latch journal"));
                return root.Elements("Lock").ToDictionary(e=>(string)e.Attribute("account"),e=>(string)e.Attribute("reason"));
            }
        }
        public static void SaveLatch(string path,string account,string reason)
        {
            lock(IoGate) {var all=ReadLatches(path);all[account]=reason;AtomicSave(path,new XElement("Latches",all.Select(kv=>new XElement("Lock",new XAttribute("account",kv.Key),new XAttribute("reason",kv.Value)))));}
        }
        public static void RemoveLatch(string path,string account)
        {
            lock(IoGate) {var all=ReadLatches(path);all.Remove(account);AtomicSave(path,new XElement("Latches",all.Select(kv=>new XElement("Lock",new XAttribute("account",kv.Key),new XAttribute("reason",kv.Value)))));}
        }
        // Same temp-file-then-replace pattern as AtomicSave, for a small text file (one line per entry).
        public static void AtomicWriteLines(string path, string[] lines)
        {
            lock (IoGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    using (var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) using (var w=new StreamWriter(f,new System.Text.UTF8Encoding(false))) { foreach(var l in lines) w.WriteLine(l); w.Flush(); f.Flush(true); }
                    if (File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }
        public static void AtomicSave(string path, XElement xml)
        {
            lock (IoGate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    if(xml.Name=="KINFX")
                    {
                        FromXml(xml);
                        if(File.Exists(path))
                        {
                            var original=XElement.Load(path);
                            FromXml(original); // Unknown or corrupt schemas must never be replaced.
                            if((int)original.Attribute("version")==2&&(int)xml.Attribute("version")==3&&!File.Exists(path+".v2.bak"))
                                File.Copy(path,path+".v2.bak",false);
                        }
                    }
                    using (var f=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) { xml.Save(f); f.Flush(true); }
                    if (File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
        }
    }
    public sealed class SerialWorker : IDisposable
    {
        readonly Queue<Action> queue = new Queue<Action>();
        readonly object gate = new object();
        readonly Action<Exception> error;
        readonly Thread thread;
        bool stopping;
        internal Action AfterWork;
        public SerialWorker(Action<Exception> errorHandler)
        { error=errorHandler; thread=new Thread(Run) { IsBackground=true, Name="KINFX serial copier" }; thread.Start(); }
        // Returns true only when the action was accepted into the mailbox. A refusal after Dispose is reported, never silent.
        // Everything accepted before Dispose still runs: Run() drains the queue before the thread exits.
        public bool Post(Action action) { lock(gate) { if(stopping)return false; queue.Enqueue(action); Monitor.Pulse(gate); return true; } }
        void Run()
        {
            while(true)
            {
                Action action;
                lock(gate) { while(queue.Count==0 && !stopping) Monitor.Wait(gate); if(queue.Count==0 && stopping)return; action=queue.Dequeue(); }
                try { action(); var after=AfterWork;if(after!=null)after(); } catch(Exception ex) { error(ex); }
            }
        }
        public bool IsCurrentThread {get{return Thread.CurrentThread==thread;}}
        public void Dispose() { lock(gate) { stopping=true; Monitor.PulseAll(gate); } if(Thread.CurrentThread!=thread) thread.Join(3000); }
    }
    public static class SessionOwnership
    {
        static readonly Dictionary<string,object> owners=new Dictionary<string,object>();
        public static bool Acquire(IEnumerable<string> keys, object owner)
        {
            lock(owners) { string[] all=keys.Distinct().ToArray(); if(all.Any(k=>owners.ContainsKey(k) && owners[k]!=owner)) return false; foreach(string k in all)owners[k]=owner; return true; }
        }
        public static void Release(string key,object owner)
        { lock(owners){object current;if(owners.TryGetValue(key,out current)&&current==owner)owners.Remove(key);} }
        public static bool Owned(string key){lock(owners)return owners.ContainsKey(key);}
        public static void Release(object owner) { lock(owners) { foreach(string key in owners.Where(x=>x.Value==owner).Select(x=>x.Key).ToArray()) owners.Remove(key); } }
    }
    public sealed class CopyLedger
    {
        readonly HashSet<string> seen = new HashSet<string>();
        public bool First(string id) { return seen.Add(id); }
        public static bool AllowNew(bool entriesArmed, bool exit) { return entriesArmed || exit; }
        // otherReserved includes all independent exits; each OCO group consumes its largest member only.
        public static int ExitBudget(int desired, int position, int otherReserved) { return Math.Max(0,Math.Min(desired,position-otherReserved)); }
    }
    public sealed class Preset
    {
        public readonly string Firm, Plan, Size, RawTarget, RawDrawdown, RawLoss, DrawdownType, RawConsistency, RawContracts;
        public Preset(string firm,string plan,string size,string target,string dd,string dll,string type,string consistency,string contracts)
        { Firm=firm; Plan=plan; Size=size; RawTarget=target; RawDrawdown=dd; RawLoss=dll; DrawdownType=type; RawConsistency=consistency; RawContracts=contracts; }
        public string Key { get { return Firm+" / "+Plan+" / "+Size; } }
        public string Notes { get { return Key+"\nSource PT "+RawTarget+"; DD "+RawDrawdown+" ("+DrawdownType+"); DLL "+RawLoss+"; mini cap "+RawContracts+"; consistency "+RawConsistency+
            "\nSource: propfirmsdrama.com/full-comparison/ — 2026-10-02; TPT 2026-08-31. Verify current firm rules. Funded/eval stages differ; scaling may lower cap.\nDD amount is NOT an absolute equity floor. Confirm your floor manually. Optional/soft DLL stays off unless chosen. Consistency is advisory, needs supplied history."; } }
        static double Amount(string raw) { double value; return raw.StartsWith("$") && double.TryParse(raw.Substring(1),NumberStyles.Number,CultureInfo.InvariantCulture,out value) ? value : 0; }
        public RiskSettings Apply(RiskSettings current, string instrumentRoot, bool optionalLoss)
        {
            RiskSettings s=current.Clone(); s.Preset=Key; s.DrawdownType=DrawdownType; s.TrailDistance=Amount(RawDrawdown); s.LocalTrail=false;
            // Evaluation PT is account-lifetime metadata, never the user's DAILY target.
            // Preserve the explicit local target when loading a firm template.
            s.Target=current.Target;
            s.Loss=Amount(RawLoss);
            if (Firm=="Topstep" || !RawLoss.StartsWith("$")) s.Loss=0;
            if (optionalLoss) { int i=RawLoss.IndexOf('$'); if(i>=0) { string n=new string(RawLoss.Substring(i+1).TakeWhile(c=>char.IsDigit(c)||c==','||c=='.').ToArray()); double v; if(double.TryParse(n,NumberStyles.Number,CultureInfo.InvariantCulture,out v)) s.Loss=v; } }
            int cap; int multiple= new[]{"MES","MNQ","M2K","MYM"}.Contains(instrumentRoot) ? 10 : new[]{"ES","NQ","RTY","YM"}.Contains(instrumentRoot) ? 1 : 0;
            if (multiple>0 && int.TryParse(RawContracts,out cap)) s.MaxContracts=cap*multiple;
            int pct=RawConsistency.IndexOf('%'); s.Consistency=0;
            if(pct>0) { string n=new string(RawConsistency.Substring(0,pct).Reverse().TakeWhile(char.IsDigit).Reverse().ToArray()); double v; if(double.TryParse(n,out v))s.Consistency=v; }
            return s;
        }
    }
    public static class PresetCatalog
    {
        public static readonly List<Preset> All = new List<Preset>
        {
            new Preset("Tradeify","Growth","25K","$1,500","$1,000","$600","EOD Trail","無","1"),
            new Preset("Tradeify","Growth","50K","$3,000","$2,000","$1,250","EOD Trail","無","4"),
            new Preset("Tradeify","Growth","100K","$6,000","$3,500","$2,500","EOD Trail","無","8"),
            new Preset("Tradeify","Growth","150K","$9,000","$5,000","$3,750","EOD Trail","無","12"),
            new Preset("Tradeify","Select Eval","25K","$1,500","$1,000","無","EOD Trail","40%","1"),
            new Preset("Tradeify","Select Eval","50K","$3,000","$2,000","無","EOD Trail","40%","4"),
            new Preset("Tradeify","Select Eval","100K","$6,000","$3,000","無","EOD Trail","40%","8"),
            new Preset("Tradeify","Select Eval","150K","$9,000","$4,500","無","EOD Trail","40%","12"),
            new Preset("Tradeify","Select Eval","300K","$14,000","$6,000","無","EOD Trail","40%","—"),
            new Preset("Tradeify","→ Select Flex","50K","$3,000","$2,000","無","EOD Trail","Funded無","4"),
            new Preset("Tradeify","→ Select Daily","50K","$3,000","$2,000","$1,000 Soft","EOD Trail","Funded無","4"),
            new Preset("Tradeify","→ Select Flex","300K","$14,000","$6,000","無","EOD Trail","Funded無","—"),
            new Preset("Tradeify","→ Select Daily","300K","$14,000","$5,000","$2,500 Soft","EOD Trail","Funded無","—"),
            new Preset("Tradeify","Lightning","25K","$1,500","$1,000","無","EOD Trail","—","1"),
            new Preset("Tradeify","Lightning","50K","$3,000","$2,000","$1,250","EOD Trail","—","4"),
            new Preset("Tradeify","Lightning","100K","$6,000","$4,000","$2,500","EOD Trail","—","8"),
            new Preset("Tradeify","Lightning","150K","$7,500","$5,250","$3,000","EOD Trail","—","12"),
            new Preset("Lucid","Pro","25K","$1,250","$1,000","可選","EOD Trail","40%","2"),
            new Preset("Lucid","Pro","50K","$3,000","$2,000","可選 $1,200","EOD Trail","40%","4"),
            new Preset("Lucid","Pro","100K","$6,000","$3,000","可選 $1,800","EOD Trail","40%","6"),
            new Preset("Lucid","Pro","150K","$9,000","$4,500","可選 $2,700","EOD Trail","40%","10"),
            new Preset("Lucid","Flex","25K","$1,250","$1,000","可選","EOD Trail","50%","2"),
            new Preset("Lucid","Flex","50K","$3,000","$2,000","可選","EOD Trail","50%","4"),
            new Preset("Lucid","Flex","100K","$6,000","$3,000","可選","EOD Trail","50%","6"),
            new Preset("Lucid","Flex","150K","$9,000","$4,500","可選","EOD Trail","50%","10"),
            new Preset("Lucid","Daily","25K","$1,250","$1,000","可選 $600","EOD／Intraday 自選","50%","2"),
            new Preset("Lucid","Daily","50K","$3,000","$2,000","可選 $1,200","EOD／Intraday 自選","50%","4"),
            new Preset("Lucid","Daily","100K","$6,000","$3,000","可選 $1,800","EOD／Intraday 自選","50%","6"),
            new Preset("Lucid","Daily","150K","$9,000","$4,500","可選 $2,700","EOD／Intraday 自選","50%","10"),
            new Preset("Lucid","Direct","25K","$1,250","$1,000","無","EOD Trail","20%","2"),
            new Preset("Lucid","Direct","50K","$3,000","$2,000","$1,200","EOD Trail","20%","4"),
            new Preset("Lucid","Direct","100K","$6,000","$3,500","$2,100","EOD Trail","20%","6"),
            new Preset("Lucid","Direct","150K","$9,000","$5,000","$3,000","EOD Trail","20%","10"),
            new Preset("Lucid","Maxx","25K","$1,250","$1,000","無","EOD Trail","40%","—"),
            new Preset("Lucid","Maxx","50K","$3,000","$2,000","無","EOD Trail","40%","—"),
            new Preset("Lucid","Maxx","100K","$6,000","$3,000","無","EOD Trail","40%","—"),
            new Preset("Lucid","Maxx","150K","$9,000","$4,500","無","EOD Trail","40%","—"),
            new Preset("Apex","EOD NoFee","25K","$1,500","$1,000","$500","EOD Trail","無","4"),
            new Preset("Apex","EOD NoFee","50K","$3,000","$2,000","$1,000","EOD Trail","無","6"),
            new Preset("Apex","EOD NoFee","100K","$6,000","$3,000","$1,500","EOD Trail","無","8"),
            new Preset("Apex","EOD NoFee","150K","$9,000","$4,000","$2,000","EOD Trail","無","12"),
            new Preset("Apex","Intraday NoFee","25K","$1,500","$1,000","無","Intraday Trail","無","4"),
            new Preset("Apex","Intraday NoFee","50K","$3,000","$2,000","無","Intraday Trail","無","6"),
            new Preset("Apex","Intraday NoFee","100K","$6,000","$3,000","無","Intraday Trail","無","8"),
            new Preset("Apex","Intraday NoFee","150K","$9,000","$4,000","無","Intraday Trail","無","12"),
            new Preset("Phidias","E2L OTP","25K","$1,500","$500","無","Static","無","2"),
            new Preset("Phidias","E2L OTP","50K","$2,500","$650","無","Static","無","5"),
            new Preset("Phidias","E2L OTP","100K","$3,500","$800","無","Static","無","7"),
            new Preset("Phidias","E2L OTP","150K","$4,500","$1,000","無","Static","無","9"),
            new Preset("Phidias","Fund OTP","50K","$4,000","$2,500","無","EOD Trail","CASH 30%","10"),
            new Preset("Phidias","Fund OTP","100K","$6,000","$3,000","無","EOD Trail","CASH 30%","14"),
            new Preset("Phidias","Fund OTP","150K","$9,000","$4,500","無","EOD Trail","CASH 30%","17"),
            new Preset("FTMO","Growth","50K","$3,000","$2,000","無","EOD Trail","40%","5"),
            new Preset("FTMO","Growth","100K","$6,000","$3,500","無","EOD Trail","40%","10"),
            new Preset("FTMO","Growth","150K","$9,000","$5,000","無","EOD Trail","40%","15"),
            new Preset("FTMO","Pro","50K","$3,000","$3,000","$1,000","EOD Trail","50%","5"),
            new Preset("FTMO","Pro","100K","$6,000","$4,500","$1,500","EOD Trail","50%","10"),
            new Preset("FTMO","Pro","150K","$9,000","$6,000","$2,000","EOD Trail","50%","15"),
            new Preset("Earn2Trade","Gauntlet Mini","50K","$3,000","$2,000","$1,100","EOD Trail","30%","6"),
            new Preset("Earn2Trade","Gauntlet Mini","100K","$6,000","$3,500","$2,200","EOD Trail","30%","12"),
            new Preset("Earn2Trade","Gauntlet Mini","150K","$9,000","$4,500","$3,300","EOD Trail","30%","15"),
            new Preset("Earn2Trade","Gauntlet Mini","200K","$11,000","$6,000","$4,400","EOD Trail","30%","16"),
            new Preset("E8","Zero Starter","50K","$3,000","$1,500","無","EOD-Dynamic","40%","—"),
            new Preset("E8","Zero Starter","100K","$6,500","$3,000","無","EOD-Dynamic","40%","—"),
            new Preset("E8","Zero Starter","200K","$13,500","$6,000","無","EOD-Dynamic","40%","—"),
            new Preset("E8","Zero MAX","50K","$3,000","$1,500","無","EOD-Dynamic","40%","—"),
            new Preset("E8","Zero MAX","100K","$6,500","$3,000","無","EOD-Dynamic","40%","—"),
            new Preset("E8","Zero MAX","200K","$13,500","$6,000","無","EOD-Dynamic","40%","—"),
            new Preset("E8","Signature","25K","$1,500","$1,000","Pause $500","EOD Dynamic","35% payout","—"),
            new Preset("E8","Signature","50K","$3,000","$2,000","Pause $1,000","EOD Dynamic","35% payout","—"),
            new Preset("E8","Signature","100K","$6,000","$3,000","Pause $2,000","EOD Dynamic","35% payout","—"),
            new Preset("E8","Signature","150K","$9,000","$4,000","Pause $3,000","EOD Dynamic","35% payout","—"),
            new Preset("Topstep","Combine 標準","50K","$3,000","$2,000","$1,000","MLL","50% Eval","5"),
            new Preset("Topstep","Combine 標準","100K","$6,000","$3,000","$2,000","MLL","50% Eval","10"),
            new Preset("Topstep","Combine 標準","150K","$9,000","$4,500","$3,000","MLL","50% Eval","15"),
            new Preset("Topstep","XFA Standard","50K","$0","$2,000","可選","MLL","Funded無","5"),
            new Preset("Topstep","XFA Consistency","50K","$0","$2,000","可選","MLL","40% Funded","5"),
            new Preset("MFFU","Rapid","25K","$1,500","$1,000","無","EOD→Intraday**","50%","—"),
            new Preset("MFFU","Rapid","50K","$3,000","$2,000","無","EOD→Intraday**","50%","—"),
            new Preset("MFFU","Rapid","100K","$6,000","$3,000","無","EOD→Intraday**","50%","—"),
            new Preset("MFFU","Rapid","150K","$9,000","$4,500","無","EOD→Intraday**","50%","—"),
            new Preset("MFFU","Builder","50K","$3,000","$2,000","無","EOD Trail","—","—"),
            new Preset("Take Profit Trader","Test","50K","$3,000","$2,000","—","EOD Trail","—","6"),
        };
    }
    // Detects a changed account list. Pure: names only, no account / engine / dispatch access.
    public sealed class AccountSyncResult { public bool Changed; public string[] Added=new string[0]; public string[] Removed=new string[0]; }
    public enum AccountSyncAction { None, Reload, Notify, Defer }
    public static class AccountSync
    {
        // Decision only (pure). Copying always wins: the table of a live session is never rebuilt, the user is only told.
        // An in-progress edit is never discarded: the reload waits.
        public static AccountSyncAction Decide(AccountSyncResult diff,bool attached,bool editing)
        {
            if(diff==null||!diff.Changed)return AccountSyncAction.None;
            if(attached)return AccountSyncAction.Notify;
            return editing?AccountSyncAction.Defer:AccountSyncAction.Reload;
        }
        static System.Collections.Generic.HashSet<string> Names(System.Collections.Generic.IEnumerable<string> x)
        {
            var set=new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            if(x!=null)foreach(var n in x)if(!string.IsNullOrEmpty(n))set.Add(n);   // NinjaTrader account names are case-sensitive
            return set;
        }
        public static AccountSyncResult Diff(System.Collections.Generic.IEnumerable<string> current,System.Collections.Generic.IEnumerable<string> latest)
        {
            var a=Names(current);var b=Names(latest);
            var added=b.Where(n=>!a.Contains(n)).OrderBy(n=>n,StringComparer.Ordinal).ToArray();
            var removed=a.Where(n=>!b.Contains(n)).OrderBy(n=>n,StringComparer.Ordinal).ToArray();
            return new AccountSyncResult{Changed=added.Length+removed.Length>0,Added=added,Removed=removed};
        }
    }
    // Contract-name helper. A convenience only: Instrument.GetInstrument stays the final authority, and an explicit month is never silently rolled.
    // Front() answers only for roots whose expiry cycle is quarterly (a safe default); metals / energy have no safe default, so the user types the month.
    public static class ContractRoll
    {
        sealed class Spec { public int[] Months; public bool SafeFront; }
        static readonly int[] Quarterly=new[]{3,6,9,12};
        static readonly System.Collections.Generic.Dictionary<string,Spec> Roots=BuildRoots();
        static System.Collections.Generic.Dictionary<string,Spec> BuildRoots()
        {
            var d=new System.Collections.Generic.Dictionary<string,Spec>(StringComparer.Ordinal);
            foreach(var r in new[]{"ES","MES","NQ","MNQ","YM","MYM","RTY","M2K"})d[r]=new Spec{Months=Quarterly,SafeFront=true};
            foreach(var r in new[]{"GC","MGC"})d[r]=new Spec{Months=new[]{2,4,6,8,10,12},SafeFront=false};
            foreach(var r in new[]{"SI","SIL"})d[r]=new Spec{Months=new[]{3,5,7,9,12},SafeFront=false};
            foreach(var r in new[]{"CL","MCL"})d[r]=new Spec{Months=new[]{1,2,3,4,5,6,7,8,9,10,11,12},SafeFront=false};
            return d;
        }
        const string Codes="FGHJKMNQUVXZ";
        static string Format(string root,int month,int year){return root+" "+month.ToString("00",CultureInfo.InvariantCulture)+"-"+(year%100).ToString("00",CultureInfo.InvariantCulture);}
        static string Clean(string s){return string.IsNullOrWhiteSpace(s)?"":s.Trim().ToUpperInvariant();}
        public static string Front(string root,DateTime now)
        {
            Spec spec;var r=Clean(root);
            if(r.Length==0||!Roots.TryGetValue(r,out spec)||!spec.SafeFront)return null;
            bool estimated;return QuarterlyFront(r,now.Date,out estimated);
        }
        // The front quarterly contract = the newest contract whose roll date <= today. Known dates come from
        // InstrumentCatalog.QuarterlyRolls (read from NinjaTrader 8.1.8.3); outside that table the roll date is
        // estimated as the Monday (3rd Friday minus 4 days) of the PREVIOUS quarter's expiry week, and EstimatedFront
        // reports true so the UI can log that the date was estimated.
        static string QuarterlyFront(string root,DateTime day,out bool estimated)
        {
            estimated=false;
            var rows=InstrumentCatalog.QuarterlyRolls;
            string best=null;DateTime bestDate=DateTime.MinValue;
            for(int y=day.Year-1;y<=day.Year+2;y++)
                foreach(int m in Quarterly)
                {
                    DateTime roll;bool est;
                    var known=KnownRoll(rows,y,m);
                    if(known.HasValue){roll=known.Value;est=false;}
                    else{roll=EstimatedRollDate(y,m);est=true;}
                    if(roll<=day&&roll>bestDate){bestDate=roll;best=Format(root,m,y);estimated=est;}
                }
            return best;
        }
        static DateTime? KnownRoll(InstrumentCatalog.RollRow[] rows,int year,int month)
        {
            foreach(var row in rows)if(row.Year==year&&row.Month==month)return row.Date;
            return null;
        }
        static DateTime EstimatedRollDate(int year,int month)
        {
            int prevMonth=month-3,prevYear=year;
            if(prevMonth<=0){prevMonth+=12;prevYear--;}
            return ThirdFriday(prevYear,prevMonth).AddDays(-4);
        }
        static DateTime ThirdFriday(int year,int month)
        {
            var first=new DateTime(year,month,1);
            int offset=((int)DayOfWeek.Friday-(int)first.DayOfWeek+7)%7;
            return first.AddDays(offset+14);
        }
        // True when the front contract for a quarterly root was determined by the estimate formula, not the known table.
        public static bool EstimatedFront(string root,DateTime now)
        {
            Spec spec;var r=Clean(root);
            if(r.Length==0||!Roots.TryGetValue(r,out spec)||!spec.SafeFront)return false;
            bool estimated;QuarterlyFront(r,now.Date,out estimated);return estimated;
        }
        // Next `count` listed months for a root starting after the current month (picker for metals / energy; never the front).
        public static string[] NextMonths(string root,int count,DateTime now)
        {
            Spec spec;var r=Clean(root);
            if(r.Length==0||!Roots.TryGetValue(r,out spec))return new string[0];
            var list=new System.Collections.Generic.List<string>();
            var start=new DateTime(now.Year,now.Month,1);
            for(int add=1;add<=24&&list.Count<count;add++){var d=start.AddMonths(add);if(spec.Months.Contains(d.Month))list.Add(Format(r,d.Month,d.Year));}
            return list.ToArray();
        }
        static string Explicit(string root,int month,int year)
        {
            Spec spec;
            if(!Roots.TryGetValue(root,out spec)||month<1||month>12||!spec.Months.Contains(month)||year<2000||year>2099)return null;
            return Format(root,month,year);
        }
        public static string Normalize(string text,DateTime now)
        {
            var t=Clean(text);
            if(t.Length==0)return null;
            if(Roots.ContainsKey(t))return Front(t,now);
            var rx=System.Text.RegularExpressions.Regex.Match(t,@"^([A-Z0-9]+) (\d{2})-(\d{2})$");
            if(!rx.Success)rx=System.Text.RegularExpressions.Regex.Match(t,@"^([A-Z0-9]+?)(\d{2})(\d{2})$");
            if(rx.Success)return Explicit(rx.Groups[1].Value,int.Parse(rx.Groups[2].Value,CultureInfo.InvariantCulture),2000+int.Parse(rx.Groups[3].Value,CultureInfo.InvariantCulture));
            var code=System.Text.RegularExpressions.Regex.Match(t,@"^([A-Z0-9]+?)([FGHJKMNQUVXZ])(\d)$");
            if(code.Success)
            {
                int year=(now.Year/10)*10+int.Parse(code.Groups[3].Value,CultureInfo.InvariantCulture);
                if(year<now.Year)year+=10;
                return Explicit(code.Groups[1].Value,Codes.IndexOf(code.Groups[2].Value[0])+1,year);
            }
            return null;
        }
    }
    // Pure helpers shared by the dashboard and the offline tests. No Account, engine or UI access.
    public sealed class StartSummaryRow
    {
        public string Name="";
        public RiskSettings Settings=new RiskSettings();
        public double Ratio { get{return Settings.Ratio;} set{Settings.Ratio=value;} }
        public int OwnedAbs, PendingEntries;
    }
    // Which grid columns the user hid. One "hide=<grid>:<column key>" per line in columns.txt; unknown grids / keys / lines are ignored.
    // Safety columns (follow tick, state, Off, Flat, Qty, connection, Tgt, DLL ...) can never be hidden, whatever the file says. The account name can be
    // hidden (the Alias column identifies the row and its tooltip shows the full name; every confirmation window names the full account).
    // Defaults, Parse, Serialize and Visible do not touch a file or the UI. Load reads columns.txt: a missing or unreadable path is Defaults().
    public static class ColumnPrefs
    {
        public const string Copy="copy", Risk="risk";
        static readonly Dictionary<string,string[]> hideable=new Dictionary<string,string[]>(StringComparer.Ordinal)
        {
            {Copy,new[]{"Acct","Alias","Tgt","DLL","P/L","Bal","Drift"}},
            {Risk,new[]{"Acct","Alias","Grp","FlatLim","Max","P/L","CCY","To Tgt","Loss left","Preset","Cons"}},
        };
        // Hidden until the user shows them (user request 2026-10-15: the account name takes too much room; the Alias identifies the account,
        // every account gets an alias automatically and the Alias cell's tooltip shows the full name). "show=" in columns.txt reveals one.
        // Settings also hides Preset, Cons, CCY and P/L by default (P/L is on Monitor): with every column shown the Settings table needed
        // a horizontal scrollbar at the default 1160 px window (real NT 2026-10-17). The Columns button shows any of them again.
        static readonly string[] hiddenByDefault={Copy+":Acct",Risk+":Acct",Risk+":Preset",Risk+":Cons",Risk+":CCY",Risk+":P/L"};
        public static HashSet<string> Defaults(){return new HashSet<string>(hiddenByDefault,StringComparer.Ordinal);}
        // Missing, blank or unreadable columns.txt keeps the default hidden columns. A readable file is parsed, so show= can reveal one.
        public static HashSet<string> Load(string path){try{if(!string.IsNullOrEmpty(path)&&File.Exists(path))return Parse(File.ReadAllLines(path));}catch{}return Defaults();}
        // An alias for an account that has none, so the row stays identifiable with the account-name column hidden. Short names stay as they are (Sim101);
        // long ones keep their leading letters and the last 4 characters (FIRMAB..0001). Display only: the user can change it; it never selects an account.
        public static string DefaultAlias(string name)
        {
            if(string.IsNullOrEmpty(name))return "";
            if(name.Length<=12)return name;
            int n=0;while(n<name.Length&&n<6&&char.IsLetter(name[n]))n++;
            return name.Substring(0,n)+".."+name.Substring(name.Length-4);
        }
        public static string[] Hideable(string grid){string[] k;return grid!=null&&hideable.TryGetValue(grid,out k)?(string[])k.Clone():new string[0];}
        public static bool CanHide(string grid,string key){string[] k;return grid!=null&&key!=null&&hideable.TryGetValue(grid,out k)&&Array.IndexOf(k,key)>=0;}
        public static HashSet<string> Parse(IEnumerable<string> lines)
        {
            var h=Defaults();
            if(lines==null)return h;
            foreach(var raw in lines)
            {
                if(raw==null)continue; string t=raw.Trim(); if(t.Length==0||t.StartsWith("#"))continue;
                int eq=t.IndexOf('='); if(eq<0)continue; string verb=t.Substring(0,eq).Trim(); if(verb!="hide"&&verb!="show")continue;
                string v=t.Substring(eq+1).Trim(); int c=v.IndexOf(':'); if(c<0)continue;
                string grid=v.Substring(0,c).Trim(), key=v.Substring(c+1).Trim();
                if(!CanHide(grid,key))continue;
                if(verb=="hide")h.Add(grid+":"+key);else h.Remove(grid+":"+key);
            }
            return h;
        }
        public static string[] Serialize(HashSet<string> hidden)
        {
            var list=new List<string>{"# KINFX Trade Copier: columns hidden by the user (right-click a column header, or the Columns button). Delete a line (or this file) to show it again."};
            foreach(var grid in new[]{Copy,Risk})foreach(var k in hideable[grid])
            {
                string id=grid+":"+k;bool hide=hidden!=null&&hidden.Contains(id);
                if(hide)list.Add("hide="+id);else if(Array.IndexOf(hiddenByDefault,id)>=0)list.Add("show="+id);
            }
            return list.ToArray();
        }
        public static bool Visible(string grid,string key,HashSet<string> hidden){return !CanHide(grid,key)||hidden==null||!hidden.Contains(grid+":"+key);}
    }
    public static class ConfirmPrefs
    {
        // Unlock is deliberately not here: it is the only explicit unlock path, so its question is always asked.
        public const string Start="start", Resume="resume", FlatOne="flatOne", FlattenScope="flatten";
        public static readonly string[] Kinds={Start,Resume,FlatOne,FlattenScope};
        public static bool Known(string kind){return kind!=null&&Array.IndexOf(Kinds,kind)>=0;}
        // The switch is chosen by the BUTTON pressed, never by how many rows are in scope: "Flatten selected" on one highlighted row is still "Flatten selected / managed".
        public static string KindFor(string command){return command=="flatOne"?FlatOne:command=="start"?Start:command=="resume"?Resume:FlattenScope;}
        // English label of a switch (as shown on the Settings tab), so log lines translate instead of printing internal codes.
        public static string Label(string kind){return kind==Start?"Start":kind==FlatOne?"Flat (row)":kind==FlattenScope?"Flatten selected / managed":kind==Resume?"Resume":kind;}
        public static HashSet<string> Parse(IEnumerable<string> lines)
        {
            var h=new HashSet<string>(StringComparer.Ordinal);
            if(lines==null)return h;
            foreach(var raw in lines)
            {
                if(raw==null)continue; string t=raw.Trim(); if(t.Length==0||t.StartsWith("#"))continue;
                int eq=t.IndexOf('='); if(eq<0)continue;
                string key=t.Substring(0,eq).Trim(), kind=t.Substring(eq+1).Trim();
                if(key=="skip"&&Known(kind))h.Add(kind);
            }
            return h;
        }
        public static string[] Serialize(HashSet<string> skipped)
        {
            var list=new List<string>{"# KINFX Trade Copier: confirmation windows turned off by the user. Delete a line (or this file) to be asked again."};
            foreach(var k in Kinds)if(skipped!=null&&skipped.Contains(k))list.Add("skip="+k);
            return list.ToArray();
        }
        public static bool MustAsk(string kind,HashSet<string> skipped)
        {
            if(!Known(kind)||skipped==null)return true;
            return !skipped.Contains(kind);
        }
    }
    public static class DashboardChoices
    {
        // Text shown before Start: who leads, on what, and for each follower what the engine WILL do for a sample leader order.
        // Uses SizingPolicy.PlanEntry, the same function the engine uses, so the preview cannot disagree with the behaviour.
        public static string StartSummary(string leader,string instrument,int sampleLeaderQty,StartSummaryRow[] followers,bool dryRun)
        {
            var sb=new System.Text.StringBuilder();
            if(dryRun)sb.Append(Lang.T("*** DRY RUN: nothing will be sent; decisions are only logged. ***")).Append("\n\n");
            sb.Append(Lang.F("Leader: {0}   Instrument: {1}",leader??Lang.T("(none)"),instrument??Lang.T("(none)"))).Append("\n");
            if(followers==null||followers.Length==0){sb.Append(Lang.T("No followers selected."));return sb.ToString();}
            sb.Append(Lang.F(followers.Length==1?"{0} follower:":"{0} followers:",followers.Length)).Append("\n");
            foreach(var f in followers)
            {
                string name=f==null?"?":f.Name;
                if(f==null||!RiskPolicy.Finite(f.Ratio)||f.Ratio<=0){sb.Append(Lang.F("  {0}  ratio invalid — will NOT copy",name)).Append("\n");continue;}
                var plan=SizingPolicy.PlanEntry(sampleLeaderQty,f.Settings,f.OwnedAbs,f.PendingEntries);
                int q=plan.Quantity;
                string ratioText=f.Ratio.ToString("R",System.Globalization.CultureInfo.InvariantCulture);
                if(f.Settings.SizingMode=="Fixed")sb.Append(name+"  "+Lang.T("Fixed")+" "+f.Settings.FixedQuantity+" → "+q);
                else sb.Append(Lang.F(q==1?"  {0}  ratio {1}  → {2} lot when the leader trades {3}":"  {0}  ratio {1}  → {2} lots when the leader trades {3}",name,ratioText,q,sampleLeaderQty));
                if(plan.Reason.Length>0)sb.Append(" — ").Append(Lang.Show(plan.Reason));
                if(q==0)sb.Append(" ").Append(Lang.T("(would NOT copy)"));
                sb.Append("\n");
            }
            return sb.ToString().TrimEnd('\n');
        }
    }
    // PURE: instrument picker catalog + the known CME quarterly rollover table. No UI, no accounts, no file access.
    public static class InstrumentCatalog
    {
        // UI / test clock. Tests pin it to a fixed date; the picker's front month and the header hint follow it.
        internal static Func<DateTime> Now=()=>DateTime.Now;

        // One row of the CME equity-index rollover table read from NinjaTrader 8.1.8.3 (MasterInstruments.UserData).
        // "Contract X becomes the front contract on Date". Same for every quarterly index root.
        public sealed class RollRow { public DateTime Date; public int Month; public int Year; }
        public static readonly RollRow[] QuarterlyRolls=new RollRow[]
        {
            new RollRow{Date=new DateTime(2026,6,12),Month=9,Year=2026},
            new RollRow{Date=new DateTime(2026,9,14),Month=12,Year=2026},
            new RollRow{Date=new DateTime(2026,12,14),Month=3,Year=2027},
            new RollRow{Date=new DateTime(2027,3,9),Month=6,Year=2027},
            new RollRow{Date=new DateTime(2027,6,7),Month=9,Year=2027},
        };

        // Picker entries. Header rows have Root==null; contract rows carry the full text to write (Front) and a description.
        public sealed class Entry { public string Root; public string Front; public string Description; public bool Header; public bool ChooseMonth; }

        public sealed class RootInfo { public string Root; public string Group; public string Description; }
        public static readonly RootInfo[] Roots=new RootInfo[]
        {
            new RootInfo{Root="MNQ",Group="Equity index",Description="Micro Nasdaq-100"},
            new RootInfo{Root="NQ",Group="Equity index",Description="Nasdaq-100"},
            new RootInfo{Root="MES",Group="Equity index",Description="Micro S&P 500"},
            new RootInfo{Root="ES",Group="Equity index",Description="S&P 500"},
            new RootInfo{Root="MYM",Group="Equity index",Description="Micro Dow"},
            new RootInfo{Root="YM",Group="Equity index",Description="Dow"},
            new RootInfo{Root="M2K",Group="Equity index",Description="Micro Russell 2000"},
            new RootInfo{Root="RTY",Group="Equity index",Description="Russell 2000"},
            new RootInfo{Root="MGC",Group="Metals",Description="Micro Gold"},
            new RootInfo{Root="GC",Group="Metals",Description="Gold"},
            new RootInfo{Root="SIL",Group="Metals",Description="Micro Silver"},
            new RootInfo{Root="SI",Group="Metals",Description="Silver"},
            new RootInfo{Root="MCL",Group="Energy",Description="Micro Crude Oil"},
            new RootInfo{Root="CL",Group="Energy",Description="Crude Oil"},
        };

        public static bool IsKnown(string root)
        {
            var r=(root??"").Trim().ToUpperInvariant();
            foreach(var info in Roots)if(info.Root==r)return true;
            return false;
        }

        static RootInfo Find(string root)
        {
            var r=(root??"").Trim().ToUpperInvariant();
            foreach(var info in Roots)if(info.Root==r)return info;
            return null;
        }

        // The standard grouped list (headers + every root), no recent section.
        public static Entry[] Items { get { return Build(new string[0]); } }

        // Grouped list with the most-recently-picked roots first (validated, deduplicated, max 5), under a "Recent" header.
        public static Entry[] Build(System.Collections.Generic.IEnumerable<string> recentRoots)
        {
            var now=Now();
            var list=new System.Collections.Generic.List<Entry>();
            var recent=new System.Collections.Generic.List<string>();
            if(recentRoots!=null)
                foreach(var raw in recentRoots)
                {
                    var root=(raw??"").Trim().ToUpperInvariant();
                    if(root.Length==0||!IsKnown(root)||recent.Contains(root))continue;
                    recent.Add(root);
                    if(recent.Count>=5)break;
                }
            if(recent.Count>0)
            {
                list.Add(new Entry{Header=true,Description="Recent"});
                foreach(var root in recent)AddRoot(list,root,now);
            }
            string group=null;
            foreach(var info in Roots)
            {
                if(info.Group!=group){list.Add(new Entry{Header=true,Description=info.Group});group=info.Group;}
                AddRoot(list,info.Root,now);
            }
            return list.ToArray();
        }

        static void AddRoot(System.Collections.Generic.List<Entry> list,string root,DateTime now)
        {
            var info=Find(root);if(info==null)return;
            var front=ContractRoll.Front(root,now);
            if(front!=null){list.Add(new Entry{Root=root,Front=front,Description=info.Description});return;}
            foreach(var month in ContractRoll.NextMonths(root,2,now))
                list.Add(new Entry{Root=root,Front=month,Description=info.Description,ChooseMonth=true});
        }

        // True when the front contract for a quarterly root came from the estimate fallback, not the known table.
        public static bool IsEstimated(string root,DateTime now){return ContractRoll.EstimatedFront(root,now);}
    }
    // PURE: tested NinjaTrader version vs the running one. A mismatch is a warning, never a block.
    public static class NtVersion
    {
        public const string Tested="8.1.9.3";
        // "" when the running build matches the tested one; otherwise a translated warning naming both.
        public static string Notice(string actual)
        {
            var a=(actual??"").Trim();
            if(a.Length==0||a==Tested)return "";
            return Lang.F("NinjaTrader {0} is not the tested version ({1}). It may still work; report problems.",a,Tested);
        }
    }
    // Monitor-page summary card math. Pure: no account, engine or UI access.
    public static class MonitorSummary
    {
        // Lots the engine itself could not protect, parsed from a lock reason like "… 2 lots UNPROTECTED …". 0 when absent.
        public static int UnprotectedLots(string reason)
        {
            if(string.IsNullOrEmpty(reason))return 0;
            int total=0;
            foreach(System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(reason,@"(\d+)\s+lot(s)?\s+UNPROTECTED",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            {int n;if(int.TryParse(m.Groups[1].Value,System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out n))total+=n;}
            return total;
        }
        // Sum of the finite values; NaN / Infinity contribute nothing.
        public static double SumFinite(System.Collections.Generic.IEnumerable<double> values)
        {
            double sum=0;if(values==null)return 0;
            foreach(double v in values)if(RiskPolicy.Finite(v))sum+=v;
            return sum;
        }
        // Money for display: currency symbol in front ("-$1,234.50"), never the NinjaTrader enum name ("UsDollar").
        // Accepts the Currency enum name or an ISO code; unknown currencies fall back to "CODE 1,234.50" so nothing is mislabelled as dollars.
        public static string CurrencySymbol(string currency)
        {
            string c=(currency??"").Trim();
            switch(c)
            {
                case "UsDollar":case "USD":return "$";
                case "Euro":case "EUR":return "\u20AC";
                case "BritishPound":case "GBP":return "\u00A3";
                case "JapaneseYen":case "JPY":return "\u00A5";
                case "AustralianDollar":case "AUD":return "A$";
                case "CanadianDollar":case "CAD":return "C$";
                case "HongKongDollar":case "HKD":return "HK$";
                case "SingaporeDollar":case "SGD":return "S$";
                case "NewZealandDollar":case "NZD":return "NZ$";
                case "TaiwanNewDollar":case "TWD":return "NT$";
                default:return null;
            }
        }
        // NinjaTrader Currency enum name -> ISO code for currencies without a symbol above (unknown names are shown as they are).
        static readonly string[] currencyNames={"AustralianDollar","BritishPound","CanadianDollar","Euro","HongKongDollar","JapaneseYen","SwissFranc","UsDollar","KoreanWon","IndianRupee","SwedishKrona","MexicanPeso","BrazilianReal","SingaporeDollar","ChinaYuan","MalaysiaRinggit","ThailandBaht","TaiwanNewDollar","NewZealandDollar","SouthAfricanRand","CzechRepublicKoruna","NorwayKrone","DenmarkKrone","HungaryForint","PolandZloty","TurkeyLira","IsraeliShekel","RussiaRuble","SaudiRiyal"};
        static readonly string[] currencyCodes={"AUD","GBP","CAD","EUR","HKD","JPY","CHF","USD","KRW","INR","SEK","MXN","BRL","SGD","CNY","MYR","THB","TWD","NZD","ZAR","CZK","NOK","DKK","HUF","PLN","TRY","ILS","RUB","SAR"};
        public static string IsoCode(string currency){string c=(currency??"").Trim();int i=Array.IndexOf(currencyNames,c);return i>=0?currencyCodes[i]:c;}
        public static string Money(double value,string currency)
        {
            if(double.IsNaN(value)||double.IsInfinity(value))return "\u2014";
            string amount=Math.Abs(value).ToString("N2",System.Globalization.CultureInfo.InvariantCulture);
            if(amount=="0.00")value=0;
            string sign=value<0?"-":"";
            string sym=CurrencySymbol(currency);
            if(sym!=null)return sign+sym+amount;
            string code=IsoCode(currency);
            return code.Length==0?sign+amount:code+" "+sign+amount;
        }
        // The one currency when every non-empty one agrees; null when mixed (the card then shows "Mixed CCY").
        public static string SingleCurrency(System.Collections.Generic.IEnumerable<string> currencies)
        {
            string found=null;
            if(currencies!=null)foreach(string c in currencies){string t=(c??"").Trim();if(t.Length==0)continue;if(found==null)found=t;else if(!string.Equals(found,t,StringComparison.Ordinal))return null;}
            return found;
        }
    }
    // ---- WP3: log model, classifier and export. Pure: no account, engine or UI access. ----
    // One displayed log line. Level is one of Info / Order / Warn / Lock / Error. Text keeps the raw English
    // message (translated only when drawn, so history follows the picked language). LevelText / MessageText /
    // CategoryText are the translated display strings (Lang lives in the PURE region, so these stay pure).
    public sealed class CopierEvent
    {
        public DateTime Timestamp=DateTime.Now;
        public string EventCode, Severity, Category, AccountKey, Instrument, RequestId, Message;
    }
    public sealed class LogLine
    {
        public DateTime Time { get; set; }
        public string EventCode { get; set; }
        public string Level { get; set; }
        public string Account { get; set; }
        public string Category { get; set; }
        public string Text { get; set; }
        public string LevelText { get { return Lang.T(Level); } }
        public string CategoryText { get { return Lang.T(Category); } }
        public string MessageText { get { return Lang.Show(Text); } }
    }
    // Classifies a free English engine/UI log message into a LogLine. Rules are case-sensitive substrings,
    // first match wins in this order: Lock, Error, Order, Warn, else Info. Account is the longest account name
    // that occurs in the message (ordinal), else "". Category: Lock for lock lines, else Order, Session, Settings,
    // Accounts, General.
    public static class LogClassifier
    {
        // Daily log text grouped by each line's own date: file name "kinfx-yyyyMMdd.log" -> text, in time order of first appearance. Pure.
        public static List<KeyValuePair<string,string>> DailyFiles(IEnumerable<LogLine> lines)
        {
            var order=new List<string>();var text=new Dictionary<string,System.Text.StringBuilder>();
            if(lines!=null)foreach(var l in lines)
            {
                if(l==null)continue;
                string name="kinfx-"+l.Time.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+".log";
                System.Text.StringBuilder sb;if(!text.TryGetValue(name,out sb)){sb=new System.Text.StringBuilder();text[name]=sb;order.Add(name);}
                sb.Append(l.Time.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)).Append("  ").Append(l.Level).Append("  ").Append(l.Text).Append(Environment.NewLine);
            }
            return order.Select(n=>new KeyValuePair<string,string>(n,text[n].ToString())).ToList();
        }
        public static readonly string[] Levels = { "Info", "Order", "Warn", "Lock", "Error" };
        public static LogLine Classify(CopierEvent e)
        {
            return new LogLine{Time=e.Timestamp,EventCode=e.EventCode,Account=e.AccountKey??"",Category=e.Category,
                Level=e.Severity,Text=e.Message??""};
        }
        public static LogLine Classify(string message, IEnumerable<string> accountNames)
        {
            string msg = message ?? "";
            string level = "Info";
            if (IsLock(msg)) level = "Lock";
            else if (IsError(msg)) level = "Error";
            else if (IsOrder(msg)) level = "Order";
            else if (IsWarn(msg)) level = "Warn";
            string account = Account(msg, accountNames);
            string category = level == "Lock" ? "Lock" : Category(msg, level);
            return new LogLine { Level = level, Account = account, Category = category, Text = msg };
        }
        static bool StartsWithAny(string s, params string[] prefixes)
        {
            foreach (var p in prefixes) if (p != null && s.StartsWith(p, StringComparison.Ordinal)) return true;
            return false;
        }
        static bool IsLock(string s) { return s.IndexOf(" LOCK: ", StringComparison.Ordinal) >= 0 || (s.IndexOf("LOCK", StringComparison.Ordinal) >= 0 && s.IndexOf("Coverage not established", StringComparison.Ordinal) >= 0); }
        static bool IsError(string s) { return StartsWithAny(s, "ENGINE ERROR", "PROVIDER DISPATCH ERROR", "PROVIDER COMPLETION ERROR", "PERSISTENCE ERROR", "DURABLE LATCH WRITE FAILED", "FLATTEN FAILED") || s.IndexOf("UI action failed", StringComparison.Ordinal) >= 0; }
        static bool IsOrder(string s) { return StartsWithAny(s, "COPY ", "DRY RUN would send", "Flatten request", "Flat requested"); }
        static bool IsWarn(string s) { return s.IndexOf("refused", StringComparison.Ordinal) >= 0 || s.IndexOf("blocked", StringComparison.Ordinal) >= 0 || s.IndexOf("BLOCKED", StringComparison.Ordinal) >= 0 || s.IndexOf("Refused", StringComparison.Ordinal) >= 0 || s.IndexOf("not recognised", StringComparison.Ordinal) >= 0 || s.IndexOf("not available", StringComparison.Ordinal) >= 0 || s.IndexOf("Trading-day boundary", StringComparison.Ordinal) >= 0 || s.IndexOf("Confirmation skipped", StringComparison.Ordinal) >= 0 || s.IndexOf("NOT saved", StringComparison.Ordinal) >= 0; }
        static string Account(string s, IEnumerable<string> names)
        {
            if (names == null) return "";
            string best = "";
            foreach (var n in names) if (!string.IsNullOrEmpty(n) && s.IndexOf(n, StringComparison.Ordinal) >= 0 && n.Length > best.Length) best = n;
            return best;
        }
        static string Category(string s, string level)
        {
            if (level == "Order") return "Order";
            if (StartsWithAny(s, "Armed", "Start", "Stop", "Paused")) return "Session";
            if (s.IndexOf("Settings", StringComparison.Ordinal) >= 0 || s.IndexOf("saved", StringComparison.Ordinal) >= 0 || s.IndexOf("Unlock", StringComparison.Ordinal) >= 0 || s.IndexOf("unlock", StringComparison.Ordinal) >= 0) return "Settings";
            if (s.IndexOf("Account list", StringComparison.Ordinal) >= 0) return "Accounts";
            return "General";
        }
    }
    // Export-time masking: replace each account name by ACCOUNT-<n> (1-based, numbered by first appearance).
    // Longest names first so a name that is a prefix of another can never leave a half-replaced fragment.
    // Email alerts (pure). Settings live in notify.txt: "to=<address>" and one "on=<kind>" per alert kind; unknown lines are ignored.
    // Mail is sent through NinjaTrader's own default email share service (Tools > Options > General > Share services), so KINFX never stores
    // a password or SMTP server. Decide() picks which log lines alert and rate-limits them; it never touches the engine or orders.
    public static class NotifyPrefs
    {
        public const string Lock="lock", Error="error", Limit="limit", Disconnect="disconnect", Boundary="boundary", FlattenUnknown="flattenUnknown", Divergence="divergence";
        public static readonly string[] Kinds={Lock,Error,Limit,Disconnect,Boundary,FlattenUnknown,Divergence};
        public static string Label(string kind){return kind==Lock?"Account locked":kind==Error?"Errors":kind==Limit?"Target / daily loss hit":kind==Disconnect?"Leader disconnected":kind==Boundary?"Trading-day boundary":kind==FlattenUnknown?"Flatten acceptance unknown":kind==Divergence?"Divergence":kind;}
        public sealed class Settings
        {
            public bool EmailEnabled,SoundEnabled;
            public int CooldownSeconds=600;
            public int CooldownMinutes {get{return CooldownSeconds/60;}set{CooldownSeconds=value*60;}}
            public string To="";
            public readonly HashSet<string> On=new HashSet<string>(StringComparer.Ordinal);
            public bool Enabled{get{return EmailEnabled&&IsAddress(To)&&On.Count>0;}}
        }
        // Delivery is opt-in, independent of the saved destination.
        public static Settings Defaults(){var s=new Settings();foreach(var k in new[]{Lock,Error,Limit,Disconnect})s.On.Add(k);return s;}
        public static bool IsAddress(string a)
        {
            if(string.IsNullOrWhiteSpace(a))return false;a=a.Trim();
            if(a.Length>254||a.IndexOfAny(new[]{' ',',',';','\r','\n','\t','<','>','"'})>=0)return false;
            int at=a.IndexOf('@');return at>0&&at==a.LastIndexOf('@')&&a.IndexOf('.',at)>at+1&&!a.EndsWith(".");
        }
        public static Settings Parse(IEnumerable<string> lines)
        {
            var s=Defaults();if(lines==null)return s;bool anyOn=false;var on=new HashSet<string>(StringComparer.Ordinal);
            foreach(var raw in lines)
            {
                if(raw==null)continue;string t=raw.Trim();if(t.Length==0||t.StartsWith("#"))continue;
                int eq=t.IndexOf('=');if(eq<0)continue;string key=t.Substring(0,eq).Trim(),val=t.Substring(eq+1).Trim();
                int minutes;
                if(key=="email")s.EmailEnabled=val=="1";
                else if(key=="sound")s.SoundEnabled=val=="1";
                else if(key=="seconds"&&int.TryParse(val,NumberStyles.None,CultureInfo.InvariantCulture,out minutes)&&minutes<=86400)s.CooldownSeconds=minutes;
                else if(key=="cooldown"&&int.TryParse(val,NumberStyles.None,CultureInfo.InvariantCulture,out minutes)&&minutes<=1440)s.CooldownMinutes=minutes;
                else if(key=="to"){s.To=IsAddress(val)?val:"";}
                else if(key=="on"){anyOn=true;if(Array.IndexOf(Kinds,val)>=0)on.Add(val);}
                else if(key=="none"){anyOn=true;}
            }
            if(anyOn){s.On.Clear();foreach(var k in on)s.On.Add(k);}
            return s;
        }
        public static string[] Serialize(Settings s)
        {
            var list=new List<string>{"# KINFX Trade Copier: email alerts. Mail goes through NinjaTrader's default email share service; no password is stored here."};
            if(s!=null)
            {
                list.Add("email="+(s.EmailEnabled?"1":"0"));list.Add("sound="+(s.SoundEnabled?"1":"0"));
                list.Add("seconds="+s.CooldownSeconds.ToString(CultureInfo.InvariantCulture));
            }
            list.Add("to="+(s==null?"":s.To));
            if(s==null||s.On.Count==0)list.Add("none=");
            else foreach(var k in Kinds)if(s.On.Contains(k))list.Add("on="+k);
            return list.ToArray();
        }
        // Which alert kind a classified log line raises, or null. Order lines, plain info and warnings never mail.
        public static string KindOf(LogLine line)
        {
            if(line==null||line.Text==null)return null;string m=line.Text;
            if(Array.IndexOf(Kinds,line.EventCode)>=0)return line.EventCode;
            if(line.Level=="Lock")
            {
                if(m.IndexOf("Leader disconnected",StringComparison.Ordinal)>=0)return Disconnect;
                if(m.IndexOf(" LOCK: Target hit",StringComparison.Ordinal)>=0||m.IndexOf(" LOCK: Daily loss",StringComparison.Ordinal)>=0||m.IndexOf(" LOCK: Drawdown floor",StringComparison.Ordinal)>=0)return Limit;
                return Lock;
            }
            if(line.Level=="Error")return Error;
            if(m.StartsWith("Trading-day boundary",StringComparison.Ordinal))return Boundary;
            return null;
        }
        // Rate limit: configurable per kind+account (default ten minutes) and at most 20 mails per hour overall; the rest are counted
        // and summarised in the next mail. State is the caller's (one per Dashboard tab).
        public sealed class Limiter
        {
            readonly Dictionary<string,DateTime> last=new Dictionary<string,DateTime>(StringComparer.Ordinal);
            readonly Queue<DateTime> sent=new Queue<DateTime>();
            public int Suppressed;
            public const int PerHour=20;
            public bool Allow(string kind,string account,DateTime now,double cooldownMinutes=10)
            {
                while(sent.Count>0&&now-sent.Peek()>=TimeSpan.FromHours(1))sent.Dequeue();
                string key=kind+"|"+(account??"");DateTime prev;
                if((last.TryGetValue(key,out prev)&&now-prev<TimeSpan.FromMinutes(cooldownMinutes))||sent.Count>=PerHour){Suppressed++;return false;}
                last[key]=now;sent.Enqueue(now);return true;
            }
        }
        public sealed class Mail{public string Subject="",Body="";}
        // The mail for one line, or null when it must not be sent. Account names are masked like a log export.
        public static Mail Decide(Settings s,Limiter limiter,LogLine line,IEnumerable<string> accountNames,DateTime now)
        {
            if(s==null||!s.Enabled||limiter==null)return null;
            string kind=KindOf(line);if(kind==null||!s.On.Contains(kind))return null;
            if(!limiter.Allow(kind,line.Account,now,s.CooldownSeconds/60d))return null;
            int skipped=limiter.Suppressed;limiter.Suppressed=0;
            string text=LogExport.Mask(line.Text,accountNames);
            string subject="KINFX Trade Copier: "+Label(kind);
            string body=now.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture)+"  "+line.Level+"\n"+text+"\n\n"
                +(skipped>0?skipped+" more alert(s) were rate-limited since the last mail; see the Logs tab.\n":"")
                +"Sent by KINFX Trade Copier through NinjaTrader. Account names are masked. This mail never means an order was sent or cancelled.";
            return new Mail{Subject=subject,Body=body};
        }
    }
    // S1 one-click re-follow (pure): a follower is offered only when the engine closed it after a completed exit, it is flat, connected,
    // unlocked and not paused. The engine re-checks everything again (SetFollowing ON) and refuses anything not clean.
    public static class Refollow
    {
        public static bool Eligible(bool exitClosed,bool following,bool locked,bool paused,bool connected,int position)
        { return exitClosed&&!following&&!locked&&!paused&&connected&&position==0; }
        // Auto re-follow additionally needs the opt-in and a flat leader, and never re-ticks an account the user flattened by hand
        // (Flat / Flatten selected / managed followers): the engine marks that close the same way as a copied exit (review 5, 2026-10-17).
        public static bool Auto(bool optIn,bool userFlattened,bool exitClosed,bool following,bool locked,bool paused,bool connected,int position,int leaderPosition)
        { return optIn&&!userFlattened&&leaderPosition==0&&Eligible(exitClosed,following,locked,paused,connected,position); }
    }
    // S1 auto re-follow: one attempt per close. The attempt is not spent while entries are off (the engine would refuse it), and
    // entries coming back on, or a new session, give every still-closed follower a fresh attempt. No account or engine access.
    public sealed class AutoRefollowGate
    {
        readonly HashSet<string> tried=new HashSet<string>(StringComparer.Ordinal);int session=int.MinValue;bool armed;
        // Returns the names that may be re-followed now, and marks them tried.
        public string[] Take(int sessionGeneration,bool entriesArmed,IEnumerable<string> closedEligible,IEnumerable<string> stillClosed)
        {
            if(sessionGeneration!=session){session=sessionGeneration;tried.Clear();}
            var closed=new HashSet<string>(stillClosed??new string[0],StringComparer.Ordinal);tried.RemoveWhere(n=>!closed.Contains(n));
            if(entriesArmed&&!armed)tried.Clear();armed=entriesArmed;
            if(!entriesArmed)return new string[0];
            var take=(closedEligible??new string[0]).Where(n=>!tried.Contains(n)).Distinct().ToArray();
            foreach(var n in take)tried.Add(n);return take;
        }
    }
    // S1 trading-day boundary reaction. "pause" (default) = guarded pause of new entries, as before. "notify" = log only.
    public static class BoundaryMode
    {
        public const string Pause="pause", Notify="notify";
        public static string Parse(string v){return v==Notify?Notify:Pause;}
    }
    public static class LogExport
    {
        public static string Mask(string text, IEnumerable<string> names)
        {
            if (text == null) return "";
            text=System.Text.RegularExpressions.Regex.Replace(text,@"[^\s<>@,;]+@[^\s<>@,;]+","[email]");
            if (names == null) return text;
            var order = new List<string>();
            var number = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var n in names)
            {
                if (string.IsNullOrEmpty(n) || number.ContainsKey(n)) continue;
                number[n] = number.Count + 1;
                order.Add(n);
            }
            string result = text;
            foreach (var n in order.OrderByDescending(x => x.Length)) result = result.Replace(n, "ACCOUNT-" + number[n]);
            return result;
        }
        // Filesystem exceptions carry the full path (and so the operator's user name) inside ex.Message,
        // and every message logged here is written to the daily log file. Log the class of failure
        // instead: stable text, translatable, no personal path.
        public static string Reason(Exception ex)
        {
            if (ex == null) return "";
            if (ex is UnauthorizedAccessException) return "access denied";
            if (ex is IOException) return "I/O error";
            return ex.GetType().Name;
        }
        // Same rule for the places that must keep a non-filesystem message: a validation or provider
        // error keeps the sentence the UI shows, while an I/O failure collapses to its class so no
        // path reaches the log.
        public static string Detail(Exception ex)
        {
            if (ex == null) return "";
            if (ex is IOException || ex is UnauthorizedAccessException) return Reason(ex);
            return ex.Message;
        }
    }
    // Read-only avg/qty drift. Display and notification only: this type never submits, changes, cancels or flattens.
    public enum PositionConsistencyStatus
    {
        WaitingReports,
        QtyMatch,
        QtyDiverge,
        PriceDiverge,
        Unavailable
    }
    public sealed class PositionSnap
    {
        public string Instrument="";
        public int SignedQuantity;
        public int? PlannedQuantity;
        public RiskSettings Sizing;
        public bool HasAveragePrice;
        public double AveragePrice;
        public bool Connected=true;
        public bool ContractsVerified=true;
        public long EvidenceVersion;
        public DateTime EvidenceUtc;
        public DateTime ReadUtc;
        public double Ratio=1;
        public int MaxContracts=int.MaxValue;
    }
    public struct EvidenceMark
    {
        public long Version;
        public DateTime EvidenceUtc;
        public bool Tracked;
        public int Quantity;
        public bool HasAverage;
        public double Average;
    }
    public sealed class PositionConsistencyResult
    {
        public PositionConsistencyStatus Status;
        public int? QtyDelta;
        public int? ExpectedQuantity;
        public int? PriceDeltaTicks;
        public int? AdverseTicks;
        public string Badge="\u2014";
        public string Reason=PositionConsistency.ReasonNotComparable;
    }
    public static class PositionConsistency
    {
        public static readonly TimeSpan ReportGrace=TimeSpan.FromSeconds(3);
        public const string Dash="\u2014";
        public const string NotAvailable="n/a";
        public const string Disclaimer="Same side/qty does not mean same fill price. Badge only — no auto trade.";
        public const string ReasonWaiting="Waiting for position reports";
        public const string ReasonQtyMatch="Quantity matches";
        public const string ReasonQtyDiverge="Quantity diverges";
        public const string ReasonPrice="Average fill diverges";
        public const string ReasonNotComparable="Unavailable: not comparable";
        public const string ReasonContract="Unavailable: platform contract missing";
        public const string ReasonDisconnected="Unavailable: disconnected";
        public const string ReasonInstrument="Unavailable: instrument mismatch";
        public const string ReasonStale="Unavailable: stale report";
        public const string ReasonLeaderFlat="Unavailable: leader flat";
        public const string ReasonAvgMissing="Unavailable: average price missing";
        public const string ReasonTick="Unavailable: tick size invalid";
        public const string ReasonScale="Unavailable: scale settings invalid";
        public const string ReasonLeaderBaseline="Leader row is the comparison baseline";
        public const string TipExpected="Expected quantity {0} · actual delta {1}";
        public const string TipPrice="Average-price delta {0} ticks · adverse {1} ticks";
        public const string Notice="Avg drift {0}: {1} (display only — no order)";
        public const string WarnLabel="Warn if avg differs by more than";
        public const string WarnSuffix="ticks (display only)";
        public const string WarnTip="Warn if avg differs by more than N ticks (display only)";
        public const string PrefIgnored="Display preference ignored; avg warn ticks reset to the default. Badge only — no order.";
        public const string WarnInvalid="Avg warn ticks must be a whole number from 0 to 100 (display only)";
        public const string DisplayFailed="Position consistency display failed: {0}";
        public const string NotSaved="Avg warn ticks NOT saved (used for this session only): {0}";
        public const string ColumnHeader="Drift";
        public static bool ContractsReady(bool averagePriceIsPublicDouble,bool tickSizeIsPublicDouble)
        {
            return averagePriceIsPublicDouble&&tickSizeIsPublicDouble;
        }
        public static Exception Unexpected(PositionConsistencyStatus status)
        {
            switch(status)
            {
                case PositionConsistencyStatus.WaitingReports:
                case PositionConsistencyStatus.QtyMatch:
                case PositionConsistencyStatus.QtyDiverge:
                case PositionConsistencyStatus.PriceDiverge:
                case PositionConsistencyStatus.Unavailable:
                    return new InvalidOperationException("position consistency status fell through");
                default:
                    return new InvalidOperationException("unhandled position consistency status");
            }
        }
        public static EvidenceMark Note(EvidenceMark previous,int signedQty,bool hasAverage,double average,DateTime nowUtc)
        {
            bool changed=!previous.Tracked||signedQty!=previous.Quantity||hasAverage!=previous.HasAverage||(hasAverage&&average!=previous.Average);
            if(!changed)return previous;
            return new EvidenceMark{Version=previous.Version+1,EvidenceUtc=nowUtc,Tracked=true,Quantity=signedQty,HasAverage=hasAverage,Average=hasAverage?average:0};
        }
        // Report per-order plans when attached. Only an offline preview scales the aggregate.
        static int Expected(PositionSnap leader,PositionSnap follower)
        {
            if(follower.PlannedQuantity.HasValue)return follower.PlannedQuantity.Value;
            if(follower.Sizing==null)return ExpectedSignedQuantity(leader.SignedQuantity,follower.Ratio,follower.MaxContracts);
            return Math.Sign(leader.SignedQuantity)*SizingPolicy.PlanEntry(Math.Abs(leader.SignedQuantity),follower.Sizing).Quantity;
        }
        public static int ExpectedSignedQuantity(int leaderSigned,double ratio,int maxContracts)
        {
            int sign=Math.Sign(leaderSigned);
            if(sign==0||leaderSigned==int.MinValue||maxContracts<1||!RiskPolicy.Finite(ratio)||ratio<=0)return 0;
            int abs=RiskPolicy.Quantity(Math.Abs(leaderSigned),ratio);
            if(abs>maxContracts)abs=maxContracts;
            return sign*abs;
        }
        public static PositionConsistencyResult Evaluate(PositionSnap leader,PositionSnap follower,double tickSize,int thresholdTicks)
        {
            return Evaluate(leader,follower,tickSize,thresholdTicks,DateTime.UtcNow,ReportGrace);
        }
        public static PositionConsistencyResult Evaluate(PositionSnap leader,PositionSnap follower,double tickSize,int thresholdTicks,DateTime nowUtc,TimeSpan grace)
        {
            if(leader==null||follower==null)return Finish(PositionConsistencyStatus.Unavailable,ReasonNotComparable,Dash);
            if(!leader.ContractsVerified||!follower.ContractsVerified)return Finish(PositionConsistencyStatus.Unavailable,ReasonContract,NotAvailable);
            if(thresholdTicks<0||grace<TimeSpan.Zero)return Finish(PositionConsistencyStatus.Unavailable,ReasonNotComparable,Dash);
            if(!leader.Connected||!follower.Connected)return Finish(PositionConsistencyStatus.Unavailable,ReasonDisconnected,Dash);
            if(string.IsNullOrWhiteSpace(leader.Instrument)||string.IsNullOrWhiteSpace(follower.Instrument)||!string.Equals(leader.Instrument,follower.Instrument,StringComparison.Ordinal))
                return Finish(PositionConsistencyStatus.Unavailable,ReasonInstrument,Dash);
            if(!Fresh(leader,nowUtc,grace)||!Fresh(follower,nowUtc,grace))return Finish(PositionConsistencyStatus.Unavailable,ReasonStale,Dash);
            // A detached position says nothing about how many distinct Fixed entries were copied.
            if(!follower.PlannedQuantity.HasValue&&follower.Sizing!=null&&follower.Sizing.SizingMode=="Fixed")return NotComparable();
            if(Awaiting(leader,follower,nowUtc,grace))return Finish(PositionConsistencyStatus.WaitingReports,ReasonWaiting,"wait");
            if(leader.SignedQuantity==0||leader.SignedQuantity==int.MinValue)return Finish(PositionConsistencyStatus.Unavailable,ReasonLeaderFlat,Dash);
            if(!ScaleOk(follower))return Finish(PositionConsistencyStatus.Unavailable,ReasonScale,Dash);
            int expected=Expected(leader,follower);
            long deltaLong=(long)follower.SignedQuantity-expected;
            if(deltaLong>int.MaxValue||deltaLong<int.MinValue)return Finish(PositionConsistencyStatus.Unavailable,ReasonNotComparable,Dash);
            int qtyDelta=(int)deltaLong;
            bool qtyOk=qtyDelta==0;
            bool sameSide=Math.Sign(leader.SignedQuantity)==Math.Sign(follower.SignedQuantity);
            if(qtyOk&&expected!=0&&!sameSide)return NotComparable();
            int? ticks=null,adverse=null;
            bool priceOk=sameSide&&TryPrice(leader,follower,tickSize,out ticks,out adverse);
            if(!qtyOk)
            {
                string badge=FormatQty(qtyDelta);
                if(priceOk)badge+=" \u00B7 "+FormatAvg(ticks.Value,adverse.Value);
                return Finish(PositionConsistencyStatus.QtyDiverge,ReasonQtyDiverge,badge,qtyDelta,expected,priceOk?ticks:null,priceOk?adverse:null);
            }
            if(expected==0)return Finish(PositionConsistencyStatus.QtyMatch,ReasonQtyMatch,"qty 0",0,0);
            if(!leader.HasAveragePrice||!follower.HasAveragePrice)return Finish(PositionConsistencyStatus.Unavailable,ReasonAvgMissing,Dash);
            if(!priceOk)return Finish(PositionConsistencyStatus.Unavailable,ReasonTick,Dash);
            int absTicks=Math.Abs(ticks.Value);
            bool warn=absTicks>thresholdTicks;
            return Finish(warn?PositionConsistencyStatus.PriceDiverge:PositionConsistencyStatus.QtyMatch,warn?ReasonPrice:ReasonQtyMatch,FormatAvg(ticks.Value,adverse.Value),0,expected,ticks,adverse);
        }
        public static PositionConsistencyResult LeaderBaseline()
        {
            return Finish(PositionConsistencyStatus.Unavailable,ReasonLeaderBaseline,Dash);
        }
        public static PositionConsistencyResult NotComparable()
        {
            return Finish(PositionConsistencyStatus.Unavailable,ReasonNotComparable,Dash);
        }
        public static string FormatTip(PositionConsistencyResult result)
        {
            if(result==null)result=Finish(PositionConsistencyStatus.Unavailable,ReasonNotComparable,Dash);
            var sb=new System.Text.StringBuilder();
            sb.Append(result.Badge).Append(" · ").Append(Lang.T(result.Reason));
            if(result.ExpectedQuantity.HasValue&&result.QtyDelta.HasValue)
                sb.Append('\n').Append(Lang.F(TipExpected,result.ExpectedQuantity.Value,Signed(result.QtyDelta.Value)));
            if(result.PriceDeltaTicks.HasValue&&result.AdverseTicks.HasValue)
                sb.Append('\n').Append(Lang.F(TipPrice,Signed(result.PriceDeltaTicks.Value),Signed(result.AdverseTicks.Value)));
            sb.Append('\n').Append(Lang.T(Disclaimer));
            return sb.ToString();
        }
        static bool ScaleOk(PositionSnap follower)
        {
            return follower.MaxContracts>0&&RiskPolicy.Finite(follower.Ratio)&&follower.Ratio>0;
        }
        static bool Fresh(PositionSnap snap,DateTime nowUtc,TimeSpan grace)
        {
            if(snap.ReadUtc==DateTime.MinValue)return false;
            if(snap.ReadUtc>nowUtc)return true;
            return nowUtc-snap.ReadUtc<=grace;
        }
        static bool Awaiting(PositionSnap leader,PositionSnap follower,DateTime nowUtc,TimeSpan grace)
        {
            // EvidenceMark.Version counts changes on that account alone. Grace follows the leader evidence time.
            if(!WithinReportGrace(leader,nowUtc,grace))return false;
            if(leader.SignedQuantity!=0&&leader.SignedQuantity!=int.MinValue&&!ScaleOk(follower))return false;
            int expected=leader.SignedQuantity==0||leader.SignedQuantity==int.MinValue?0:Expected(leader,follower);
            return follower.SignedQuantity!=expected;
        }
        static bool WithinReportGrace(PositionSnap leader,DateTime nowUtc,TimeSpan grace)
        {
            if(leader.EvidenceUtc==DateTime.MinValue)return false;
            if(leader.EvidenceUtc>nowUtc)return true;
            return nowUtc-leader.EvidenceUtc<=grace;
        }
        static bool TryPrice(PositionSnap leader,PositionSnap follower,double tickSize,out int? ticks,out int? adverse)
        {
            ticks=null;adverse=null;
            if(follower.SignedQuantity==0||!leader.HasAveragePrice||!follower.HasAveragePrice)return false;
            int raw;
            if(!TryTickDelta(leader.AveragePrice,follower.AveragePrice,tickSize,out raw))return false;
            int sign=Math.Sign(leader.SignedQuantity);
            ticks=raw;adverse=sign<0?-raw:raw;return true;
        }
        static bool TryTickDelta(double leaderAvg,double followerAvg,double tickSize,out int ticks)
        {
            ticks=0;
            if(!RiskPolicy.Finite(leaderAvg)||!RiskPolicy.Finite(followerAvg)||!RiskPolicy.Finite(tickSize)||tickSize<=0)return false;
            if(leaderAvg<=0||followerAvg<=0)return false;
            double raw=(followerAvg-leaderAvg)/tickSize;
            if(!RiskPolicy.Finite(raw)||Math.Abs(raw)>1000000d)return false;
            double nearest=Math.Round(raw,0,MidpointRounding.AwayFromZero);
            if(!RiskPolicy.Finite(nearest)||Math.Abs(nearest)>1000000d)return false;
            ticks=(int)nearest;return true;
        }
        static string FormatQty(int delta)
        {
            if(delta>0)return "qty+"+delta.ToString(CultureInfo.InvariantCulture);
            return "qty"+delta.ToString(CultureInfo.InvariantCulture);
        }
        static string FormatAvg(int ticks,int adverse)
        {
            string body=ticks>0?"avg +"+ticks.ToString(CultureInfo.InvariantCulture)+"t":ticks<0?"avg \u2212"+Math.Abs(ticks).ToString(CultureInfo.InvariantCulture)+"t":"avg 0t";
            if(adverse>0)body+=" adverse";
            return body;
        }
        static string Signed(int value)
        {
            return value>0?"+"+value.ToString(CultureInfo.InvariantCulture):value.ToString(CultureInfo.InvariantCulture);
        }
        static PositionConsistencyResult Finish(PositionConsistencyStatus status,string reason,string badge,int? qtyDelta=null,int? expected=null,int? ticks=null,int? adverse=null)
        {
            switch(status)
            {
                case PositionConsistencyStatus.WaitingReports:
                case PositionConsistencyStatus.QtyMatch:
                case PositionConsistencyStatus.QtyDiverge:
                case PositionConsistencyStatus.PriceDiverge:
                case PositionConsistencyStatus.Unavailable:
                    break;
                default:
                    throw Unexpected(status);
            }
            return new PositionConsistencyResult{Status=status,Reason=reason,Badge=badge,QtyDelta=qtyDelta,ExpectedQuantity=expected,PriceDeltaTicks=ticks,AdverseTicks=adverse};
        }
    }
    public static class DisplayPrefs
    {
        public sealed class Settings
        {
            public int AvgWarnTicks=DefaultAvgWarnTicks;
            public bool ShowCurrency=true;
            public string Density="Comfortable";
        }
        public const int DefaultAvgWarnTicks=1;
        public const int MaxAvgWarnTicks=100;
        public static bool TryParseTicks(string text,out int ticks)
        {
            ticks=DefaultAvgWarnTicks;
            string raw=(text??"").Trim();
            if(raw.Length==0||raw.Length>3)return false;
            if(raw[0]=='0'&&raw.Length>1)return false;
            for(int i=0;i<raw.Length;i++)if(raw[i]<'0'||raw[i]>'9')return false;
            int n;
            if(!int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out n))return false;
            if(n<0||n>MaxAvgWarnTicks)return false;
            ticks=n;return true;
        }
        public static bool TryReadAvgWarnTicks(string json,out int ticks)
        {
            ticks=DefaultAvgWarnTicks;
            if(string.IsNullOrEmpty(json))return false;
            if(json[0]=='\uFEFF')json=json.Substring(1);
            var sb=new System.Text.StringBuilder();
            for(int i=0;i<json.Length;i++)
            {
                char c=json[i];
                if(c==' '||c=='\t'||c=='\r'||c=='\n')continue;
                sb.Append(c);
            }
            string s=sb.ToString();
            const string prefix="{\"avgWarnTicks\":";
            if(!s.StartsWith(prefix,StringComparison.Ordinal)||!s.EndsWith("}",StringComparison.Ordinal))return false;
            return TryParseTicks(s.Substring(prefix.Length,s.Length-prefix.Length-1),out ticks);
        }
        public static string ToJson(int ticks)
        {
            int n;
            if(!TryParseTicks(ticks.ToString(CultureInfo.InvariantCulture),out n))throw new ArgumentOutOfRangeException("ticks");
            return "{\"avgWarnTicks\":"+n.ToString(CultureInfo.InvariantCulture)+"}";
        }
        public static void SaveAvgWarnTicks(string path,int ticks)
        {
            if(string.IsNullOrEmpty(path))throw new ArgumentException("path");
            string json=ToJson(ticks);
            string dir=Path.GetDirectoryName(path);
            if(!string.IsNullOrEmpty(dir))Directory.CreateDirectory(dir);
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllText(temp,json);
                if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
            }
            finally { if(File.Exists(temp))File.Delete(temp); }
        }
    }
// BEGIN LANG TABLE (generated by scripts/gen_lang.py from i18n/strings.json; do not edit by hand)
    // Display-only translation. The English sentence IS the key; a missing translation shows English, never a blank.
    // Engine decisions, lock reasons stored in XML, log text kept in memory and everything the tests read stay English;
    // they are translated only when drawn (State tooltip, Logs tab) with Lang.Show / Lang.T.
    public static class Lang
    {
        public const string English = "en", Chinese = "zh", Japanese = "ja", Korean = "ko";
        public static readonly string[] Codes = { English, Chinese, Japanese, Korean };
        // Native names, shown in the language picker; never translated.
        public static readonly string[] Names = { "English", "中文（繁體）", "日本語", "한국어" };
        static volatile string current = English;
        public static string Current { get { return current; } }
        public static bool IsValid(string code) { return Array.IndexOf(Codes, code) >= 0; }
        public static void Set(string code) { current = IsValid(code) ? code : English; }
        // Language from the Windows UI culture (zh-* -> zh, ja -> ja, ko -> ko, anything else -> English).
        public static string FromCulture(string cultureName)
        {
            string c = (cultureName ?? "").ToLowerInvariant();
            return c.StartsWith("zh") ? Chinese : c.StartsWith("ja") ? Japanese : c.StartsWith("ko") ? Korean : English;
        }
        // NinjaTrader pins its UI thread to en-US, so the Windows display language (installed UI culture) is tried first, then the regional
        // format culture, then the thread UI culture. The first one that names zh / ja / ko wins; otherwise English.
        public static string Detect(params string[] cultureNames)
        {
            foreach (var name in cultureNames) { string code = FromCulture(name); if (code != English) return code; }
            return English;
        }
        static int Col(string code) { return code == Chinese ? 0 : code == Japanese ? 1 : 2; }
        public static string T(string en) { return T(en, current); }
        public static string T(string en, string code)
        {
            if (en == null) return "";
            if (code == English || !IsValid(code)) return en;
            string[] row;
            if (Table.TryGetValue(en, out row)) { string s = row[Col(code)]; return s.Length > 0 ? s : en; }
            return en;
        }
        // Fill a translated template. Falls back to the English template if the translated one is malformed.
        public static string F(string en, params object[] args)
        {
            string text = T(en);
            try { return string.Format(CultureInfo.InvariantCulture, text, args); }
            catch (FormatException) { return string.Format(CultureInfo.InvariantCulture, en, args); }
        }
        // Translate an already-built English message (log line, stored lock reason). Exact sentences are looked up directly;
        // otherwise each template is tried by turning its {n} holes into a pattern and refilling the translated template.
        public static string Show(string english) { return Show(english, current); }
        public static string Show(string english, string code)
        {
            if (string.IsNullOrEmpty(english) || code == English || !IsValid(code)) return english ?? "";
            string[] row;
            if (Table.TryGetValue(english, out row)) { string s = row[Col(code)]; return s.Length > 0 ? s : english; }
            // Split a "prefix: reason" style line one segment at a time so a composite message still translates its known parts.
            string composite = TranslateComposite(english, code);
            return composite ?? english;
        }
        static string TranslateComposite(string text, string code)
        {
            foreach (var p in Patterns)
            {
                var m = p.Regex.Match(text);
                if (!m.Success) continue;
                string[] row = Table[p.Key]; string tpl = row[Col(code)];
                if (tpl.Length == 0) return null;
                var args = new object[p.Holes];
                for (int i = 0; i < p.Holes; i++) args[i] = Show(m.Groups["h" + i].Value, code);
                try { return string.Format(CultureInfo.InvariantCulture, tpl, args); } catch (FormatException) { return null; }
            }
            return null;
        }
        static readonly System.Collections.Generic.Dictionary<string, string[]> Table = Build();
        static System.Collections.Generic.Dictionary<string, string[]> Build()
        {
            var t = new System.Collections.Generic.Dictionary<string, string[]>(StringComparer.Ordinal);
            t["Leader"] = new[] { "主帳戶", "リーダー", "리더" };
            t["Ratio is not a positive number"] = new[] { "比例不是正數", "比率が正の数ではない", "비율이 양수가 아님" };
            t["no daily target and no daily loss limit (0 = off)"] = new[] { "無每日目標，亦無每日虧損上限（0 = 關閉）", "日次目標なし、日次損失上限なし（0 = オフ）", "일일 목표 없음, 일일 손실 한도 없음 (0 = 끔)" };
            t["no daily loss limit (0 = off)"] = new[] { "無每日虧損上限（0 = 關閉）", "日次損失上限なし（0 = オフ）", "일일 손실 한도 없음 (0 = 끔)" };
            t["no daily target (0 = off)"] = new[] { "無每日目標（0 = 關閉）", "日次目標なし（0 = オフ）", "일일 목표 없음 (0 = 끔)" };
            t["Telemetry error"] = new[] { "遙測錯誤", "テレメトリーエラー", "텔레메트리 오류" };
            t["Target hit"] = new[] { "已達目標", "目標達成", "목표 도달" };
            t["Cancelling"] = new[] { "取消中", "取消中", "취소 중" };
            t["Rechecking"] = new[] { "重新檢查中", "再確認中", "재확인 중" };
            t["Locked"] = new[] { "已鎖定", "ロック中", "잠김" };
            t["Error"] = new[] { "錯誤", "エラー", "오류" };
            t["Paused"] = new[] { "已暫停", "一時停止中", "일시정지됨" };
            t["Copying"] = new[] { "跟單中", "コピー中", "복사 중" };
            t["Offline"] = new[] { "離線", "オフライン", "오프라인" };
            t["Demo only"] = new[] { "僅限示範", "デモのみ", "데모 전용" };
            t["Demo"] = new[] { "示範", "デモ", "데모" };
            t["Selected"] = new[] { "已選", "選択済み", "선택됨" };
            t["Off"] = new[] { "關", "オフ", "끔" };
            t[" · cancellation not confirmed"] = new[] { " · 取消尚未確認", " · キャンセル未確認", " · 취소 확인되지 않음" };
            t[" · NOTE: "] = new[] { " · 注意： ", " · 注意: ", " · 참고: " };
            t["This account Ratio must be finite and > 0"] = new[] { "此帳戶的比例必須為有限數且大於 0", "この口座の比率は有限値かつ 0 より大きい必要がある", "이 계좌의 비율은 유한한 값이며 0보다 커야 합니다" };
            t["Daily target must be a finite amount >= 0 (0 = off)"] = new[] { "每日目標必須為大於或等於 0 的有限金額（0 = 關閉）", "日次目標は 0 以上の有限の金額でなければならない（0 = オフ）", "일일 목표는 0 이상의 유한한 금액이어야 합니다 (0 = 끔)" };
            t["Daily loss must be a finite amount >= 0 (0 = off)"] = new[] { "每日虧損必須為大於或等於 0 的有限金額（0 = 關閉）", "日次損失は 0 以上の有限の金額でなければならない（0 = オフ）", "일일 손실은 0 이상의 유한한 금액이어야 합니다 (0 = 끔)" };
            t["Ratio for THIS account only · finite > 0 · follower qty = floor(leader qty × ratio) · locked while attached"] = new[] { "僅此帳戶的比例 · 有限數且大於 0 · 跟單帳戶數量 = floor(主帳戶數量 × 比例) · 連接期間鎖定", "この口座のみの比率 · 有限値かつ 0 より大きい · フォロワー数量 = floor(リーダー数量 × 比率) · 接続中はロック", "이 계좌에만 적용되는 비율 · 유한값이며 0보다 큼 · 팔로워 수량 = floor(리더 수량 × 비율) · 연결 중 잠금" };
            t["Follow account; untick stops new entries"] = new[] { "跟隨此帳戶；取消勾選將停止新進場", "この口座をフォロー；チェックを外すと新規エントリーを停止", "이 계좌를 따라감; 선택 해제 시 신규 진입 중지" };
            t["Explicit follow / OFF · pending cancels and latch may block re-enable"] = new[] { "明確跟隨 / OFF · 待處理的取消及鎖存可能阻止重新啟用", "明示的にフォロー / OFF · 保留中のキャンセルとラッチにより再有効化がブロックされる場合がある", "명시적 팔로우 / OFF · 대기 중인 취소와 래치로 인해 재활성화가 차단될 수 있음" };
            t["Follower enabled · one click"] = new[] { "跟單帳戶已啟用 · 一鍵切換", "フォロワー有効 · ワンクリック", "팔로워 활성화 · 원클릭" };
            t["Acct"] = new[] { "帳戶", "口座", "계좌" };
            t["Exact broker identity · full name on hover · differing suffix emphasized"] = new[] { "確切的券商身分 · 懸停顯示完整名稱 · 突顯不同的後綴", "正確なブローカー識別子 · ホバーで全名表示 · 異なる接尾辞を強調", "정확한 브로커 식별자 · 마우스 오버 시 전체 이름 표시 · 다른 접미사 강조" };
            t["State"] = new[] { "狀態", "状態", "상태" };
            t["Observed copy state, NOT connection or follower selection"] = new[] { "觀察到的跟單狀態，並非連線或跟單帳戶選取狀態", "観測されたコピー状態であり、接続状態やフォロワーの選択状態ではない", "관찰된 복사 상태이며 연결 또는 팔로워 선택 상태가 아님" };
            t["Per-account ATM exit mirroring"] = new[] { "逐帳戶 ATM 出場單鏡像", "口座ごとの ATM 決済注文ミラーリング", "계좌별 ATM 청산 주문 미러링" };
            t["Per-account ATM exit mirroring, NOT a native ATM clone. OFF ignores non-market SL / TP: follower can be unprotected. Market closes still copy. Frozen while attached."] = new[] { "逐帳戶 ATM 出場單鏡像，並非原生 ATM 複製。OFF 會忽略非市價 SL / TP：跟單帳戶可能無保護。市價平倉仍會跟單。連接期間凍結。", "口座ごとの ATM 決済注文ミラーリングであり、ネイティブ ATM の複製ではない。OFF では成行以外の SL / TP を無視する：フォロワーは保護されない可能性がある。成行の決済は引き続きコピーされる。接続中は固定。", "계좌별 ATM 청산 주문 미러링이며 네이티브 ATM 복제가 아닙니다. OFF는 시장가 외의 SL / TP를 무시합니다: 팔로워가 보호되지 않을 수 있습니다. 시장가 청산은 계속 복사됩니다. 연결 중에는 고정됩니다." };
            t["ATM"] = new[] { "ATM", "ATM", "ATM" };
            t["Independent ATM exit mirror · OFF can leave exposure unprotected"] = new[] { "獨立的 ATM 出場單鏡像 · OFF 可能使持倉風險無保護", "独立した ATM 決済注文ミラー · OFF ではエクスポージャーが保護されない可能性がある", "독립 ATM 청산 주문 미러 · OFF 시 노출 포지션이 보호되지 않을 수 있음" };
            t["OFF: block new entries / request owned entry cancellation; retain exits. Pending fills may still occur. Explicit follow required again; latch remains."] = new[] { "OFF：阻止新進場 / 請求取消自有進場單；保留出場單。待處理的委託仍可能成交。需再次明確跟隨；鎖存仍然保留。", "OFF：新規エントリーをブロック / 自身のエントリー注文のキャンセルを要求；決済注文は維持。保留中の注文は約定する場合がある。再度の明示的フォローが必要；ラッチは維持される。", "OFF: 신규 진입 차단 / 자체 진입 주문 취소 요청; 청산 주문은 유지. 대기 중인 주문은 체결될 수 있음. 명시적 팔로우를 다시 해야 하며 래치는 유지됨." };
            t["Stop following this account"] = new[] { "停止跟隨此帳戶", "この口座のフォローを停止", "이 계좌 따라가기 중지" };
            t["One-click OFF is not Flatten; current positions / SL / TP remain"] = new[] { "一鍵 OFF 並非 Flatten；目前持倉 / SL / TP 仍保留", "ワンクリック OFF は Flatten ではない；現在のポジション / SL / TP は維持される", "원클릭 OFF는 Flatten이 아님; 현재 포지션 / SL / TP는 유지됨" };
            t["Flat"] = new[] { "平倉", "決済", "청산" };
            t["FLAT this account only: cancels its working orders and closes its position in the session instrument after you confirm. Other accounts keep copying. The account goes OFF; re-follow explicitly. Sent once, never retried."] = new[] { "僅對此帳戶平倉：經您確認後，取消其掛單並平掉其在本次工作階段商品上的持倉。其他帳戶繼續跟單。此帳戶將轉為 OFF；需明確重新跟隨。僅發送一次，不會重試。", "この口座のみ全決済：確認後、待機中の注文をキャンセルし、セッション銘柄のポジションを決済する。他の口座はコピーを継続。この口座は OFF になり、再度明示的にフォローする必要がある。送信は 1 回のみで、再試行はしない。", "이 계좌만 청산: 확인 후 대기 주문을 취소하고 세션 종목의 포지션을 청산합니다. 다른 계좌는 계속 복사합니다. 이 계좌는 OFF가 되며 명시적으로 다시 팔로우해야 합니다. 한 번만 전송하며 재시도하지 않습니다." };
            t["Flatten this account only"] = new[] { "僅平倉此帳戶", "この口座のみ全決済", "이 계좌만 청산" };
            t["Flatten ONE account (confirmation names it). Not the same as OFF: OFF keeps the position, Flat closes it."] = new[] { "僅平倉「一個」帳戶（確認視窗會列出帳戶名稱）。與 OFF 不同：OFF 保留持倉，平倉則會平掉持倉。", "1 つの口座のみ全決済（確認画面に口座名が表示される）。OFF とは異なる：OFF はポジションを維持し、全決済はポジションを決済する。", "계좌 하나만 청산 (확인 창에 계좌 이름 표시). OFF와 다름: OFF는 포지션을 유지하고 청산은 포지션을 닫습니다." };
            t[" · green / amber / red / off"] = new[] { " · 綠 / 琥珀 / 紅 / 關閉", " · 緑 / 琥珀 / 赤 / オフ", " · 녹색 / 주황 / 빨강 / 끔" };
            t["Tgt"] = new[] { "目標", "目標", "목표" };
            t["DLL"] = new[] { "每日虧損上限", "日次損失上限", "일일 손실 한도" };
            t["Qty"] = new[] { "數量", "数量", "수량" };
            t["Bal"] = new[] { "餘額", "残高", "잔고" };
            t["DEMO · NO TRADES"] = new[] { "示範 · 無交易", "デモ · 取引なし", "데모 · 거래 없음" };
            t["Lead"] = new[] { "主帳", "リーダー", "리더" };
            t["Exact instrument"] = new[] { "確切商品", "正確な銘柄", "정확한 종목" };
            t["Inst"] = new[] { "商品", "銘柄", "종목" };
            t["→  0 followers  "] = new[] { "→  0 個跟單帳戶  ", "→  フォロワー 0  ", "→  팔로워 0명  " };
            t["▶  Start"] = new[] { "▶  開始", "▶  開始", "▶  시작" };
            t["Guarded pause · new entries only"] = new[] { "保護性暫停 · 僅限新進場", "ガード付き一時停止 · 新規エントリーのみ", "보호 일시정지 · 신규 진입만" };
            t["Stop when flat"] = new[] { "持倉歸零後停止", "フラット後に停止", "청산 후 중지" };
            t["Refresh accounts"] = new[] { "重新整理帳戶", "口座を更新", "계좌 새로고침" };
            t["Search account / alias / group / preset · Ctrl+F · Escape clears"] = new[] { "搜尋帳戶 / 別名 / 群組 / 預設 · Ctrl+F · Escape 清除", "口座 / エイリアス / グループ / プリセットを検索 · Ctrl+F · Escape でクリア", "계좌 / 별칭 / 그룹 / 프리셋 검색 · Ctrl+F · Escape로 지우기" };
            t["Filter displayed account states"] = new[] { "篩選顯示的帳戶狀態", "表示する口座状態を絞り込み", "표시할 계좌 상태 필터" };
            t["All"] = new[] { "全部", "すべて", "전체" };
            t["Tick all visible followers"] = new[] { "勾選所有可見的跟單帳戶", "表示中のフォロワーをすべて選択", "표시된 팔로워 모두 선택" };
            t["Untick all visible followers"] = new[] { "取消勾選所有可見的跟單帳戶", "表示中のフォロワーをすべて選択解除", "표시된 팔로워 모두 선택 해제" };
            t["Ratio: edit each account row"] = new[] { "比例：請於各帳戶列編輯", "比率：各口座行で編集", "비율: 각 계좌 행에서 편집" };
            t["Bulk  "] = new[] { "批次  ", "一括  ", "일괄  " };
            t["Amount for the highlighted accounts · account currency · 0 = off"] = new[] { "選取的帳戶之金額 · 帳戶幣別 · 0 = 關閉", "選択中の口座の金額 · 口座通貨 · 0 = オフ", "선택한 계좌의 금액 · 계좌 통화 · 0 = 끔" };
            t["Bulk amount"] = new[] { "批次金額", "一括金額", "일괄 금액" };
            t["Set Target on highlighted accounts"] = new[] { "為選取的帳戶設定 Tgt", "選択中の口座に Tgt を設定", "선택한 계좌에 Tgt 설정" };
            t["Set Daily loss on highlighted accounts"] = new[] { "為選取的帳戶設定每日虧損上限", "選択中の口座に日次損失上限を設定", "선택한 계좌에 일일 손실 한도 설정" };
            t["ATM on"] = new[] { "ATM 開", "ATM オン", "ATM 켬" };
            t["ATM exit-mirroring ON for highlighted accounts"] = new[] { "為選取的帳戶開啟 ATM 出場鏡像", "選択中の口座の ATM 決済ミラーリングをオン", "선택한 계좌의 ATM 청산 미러링 켬" };
            t["ATM off"] = new[] { "ATM 關", "ATM オフ", "ATM 끔" };
            t["ATM exit-mirroring OFF for highlighted accounts"] = new[] { "為選取的帳戶關閉 ATM 出場鏡像", "選択中の口座の ATM 決済ミラーリングをオフ", "선택한 계좌의 ATM 청산 미러링 끔" };
            t["Div: notify"] = new[] { "偏離：通知", "乖離：通知", "불일치: 알림" };
            t["On divergence: only lock, show red and notify (default) for highlighted accounts"] = new[] { "發生偏離時：僅鎖定、以紅色顯示並通知（預設）（套用於選取的帳戶）", "乖離発生時：ロック、赤表示、通知のみ（デフォルト）（選択中の口座）", "불일치 발생 시: 잠금, 빨간색 표시 및 알림만 수행(기본값) (선택한 계좌)" };
            t["Div: flatten 1x"] = new[] { "偏離：平倉 1 次", "乖離：全決済 1回", "불일치: 청산 1회" };
            t["From Leader"] = new[] { "取自主帳戶", "リーダーから", "리더에서" };
            t["Copy the leader row's Tgt / DLL / ATM to highlighted followers (all visible if none highlighted). One-time copy; edit any row afterwards. Ratio and ticks are not copied."] = new[] { "將主帳戶列的 Tgt / DLL / ATM 複製到選取的跟單帳戶（若未選取則套用於所有可見者）。僅複製一次；之後可自行編輯任一列。比例與勾選不會被複製。", "リーダー行の Tgt / DLL / ATM を選択中のフォロワーにコピー（未選択の場合は表示中のすべて）。1回限りのコピー；以後は各行を編集可能。比率とチェックはコピーされません。", "리더 행의 Tgt / DLL / ATM을 선택한 팔로워에 복사합니다(선택이 없으면 표시된 모든 팔로워). 1회성 복사이며 이후 각 행을 편집할 수 있습니다. 비율과 선택 표시는 복사되지 않습니다." };
            t["Optional display alias"] = new[] { "選填顯示別名", "表示エイリアス（任意）", "표시 별칭(선택)" };
            t["Independent daily local profit target · account CCY / 0 = off"] = new[] { "獨立的每日本機獲利目標 · 帳戶 CCY / 0 = 關閉", "独立した日次ローカル利益目標 · 口座 CCY / 0 = オフ", "독립 일일 로컬 수익 목표 · 계좌 CCY / 0 = 끔" };
            t["Independent daily loss limit · positive amount / 0 = off"] = new[] { "獨立的每日虧損上限 · 正數金額 / 0 = 關閉", "独立した日次損失上限 · 正の金額 / 0 = オフ", "독립 일일 손실 한도 · 양수 금액 / 0 = 끔" };
            t["Signed position · + long / − short"] = new[] { "帶正負號的持倉 · + 多 / − 空", "符号付きポジション · + ロング / − ショート", "부호 있는 포지션 · + 매수 / − 매도" };
            t["Observed session P/L in account currency · baseline is not historical daily accounting"] = new[] { "以帳戶幣別計的觀察到的本次連線 P/L · 基準值並非歷史每日帳務", "口座通貨での観測セッション P/L · ベースラインは過去の日次会計ではありません", "계좌 통화 기준 관측된 세션 P/L · 기준값은 과거 일일 회계가 아님" };
            t["CashValue in account currency; not NetLiquidation / net equity"] = new[] { "以帳戶幣別計的 CashValue；並非 NetLiquidation / 淨值", "口座通貨の CashValue；NetLiquidation / 純資産ではありません", "계좌 통화 기준 CashValue; NetLiquidation / 순자산이 아님" };
            t["Batch risk / presets"] = new[] { "批次風控 / 預設組合", "一括リスク / プリセット", "일괄 리스크 / 프리셋" };
            t["Save settings"] = new[] { "儲存設定", "設定を保存", "설정 저장" };
            t["Trading-day boundary / timezone"] = new[] { "交易日分界 / 時區", "取引日の境界 / タイムゾーン", "거래일 경계 / 시간대" };
            t["Pause highlighted accounts"] = new[] { "暫停選取的帳戶", "選択中の口座を一時停止", "선택한 계좌 일시정지" };
            t["Resume highlighted accounts · latch unchanged / no auto-arm"] = new[] { "恢復選取的帳戶 · 鎖存狀態不變 / 不會自動武裝", "選択中の口座を再開 · ラッチは変更なし / 自動アームなし", "선택한 계좌 재개 · 래치 변경 없음 / 자동 활성화 없음" };
            t["Flatten highlighted accounts (market-closes their positions)"] = new[] { "平倉選取的帳戶（以市價平掉其持倉）", "選択中の口座を全決済（ポジションを成行で決済）", "선택한 계좌 청산(포지션을 시장가로 청산)" };
            t["Grp"] = new[] { "組", "グル", "그룹" };
            t["Group account rows"] = new[] { "帳戶列分組", "口座行をグループ化", "계좌 행 그룹화" };
            t["Dry run"] = new[] { "試運行", "ドライラン", "드라이런" };
            t["DRY RUN: decide and log every order, cancel and flatten as \"DRY RUN would send ...\" but send NOTHING. Fixed for the whole session: change it only while stopped."] = new[] { "DRY RUN（試運行）：決定並記錄每一筆下單、取消與平倉為「DRY RUN would send ...」，但不會送出任何內容。整個連線期間固定：僅能在停止時變更。", "DRY RUN（ドライラン）：すべての注文・取消・全決済を判断し「DRY RUN would send ...」としてログに記録しますが、何も送信しません。セッション中は固定：変更は停止中のみ可能。", "DRY RUN(드라이런): 모든 주문, 취소, 청산을 판단하여 \"DRY RUN would send ...\"로 기록하지만 아무것도 전송하지 않습니다. 세션 전체 동안 고정: 중지 상태에서만 변경할 수 있습니다." };
            t["Broker account"] = new[] { "券商帳戶", "ブローカー口座", "브로커 계좌" };
            t["Display alias"] = new[] { "顯示別名", "表示エイリアス", "표시 별칭" };
            t["Account group"] = new[] { "帳戶群組", "口座グループ", "계좌 그룹" };
            t["Daily local profit target · 0 = off"] = new[] { "每日本機獲利目標 · 0 = 關閉", "日次ローカル利益目標 · 0 = オフ", "일일 로컬 수익 목표 · 0 = 끔" };
            t["Daily loss limit · positive value / 0 = off"] = new[] { "每日虧損上限 · 正數值 / 0 = 關閉", "日次損失上限 · 正の値 / 0 = オフ", "일일 손실 한도 · 양수 값 / 0 = 끔" };
            t["Max"] = new[] { "上限", "最大", "최대" };
            t["Maximum exact-instrument contracts"] = new[] { "完全相同商品的最大合約數", "同一銘柄の最大契約数", "동일 종목 최대 계약 수" };
            t["Observed session P/L"] = new[] { "觀察到的本次連線 P/L", "観測セッション P/L", "관측된 세션 P/L" };
            t["CCY"] = new[] { "CCY", "CCY", "CCY" };
            t["Account currency"] = new[] { "帳戶幣別", "口座通貨", "계좌 통화" };
            t["Signed position"] = new[] { "帶正負號的持倉", "符号付きポジション", "부호 있는 포지션" };
            t["Connection status"] = new[] { "連線狀態", "接続ステータス", "연결 상태" };
            t["St"] = new[] { "狀態", "状態", "상태" };
            t["Status"] = new[] { "狀態", "状態", "상태" };
            t["Copier / risk state"] = new[] { "跟單 / 風控狀態", "コピー / リスク状態", "복사 / 리스크 상태" };
            t["Preset"] = new[] { "預設組合", "プリセット", "프리셋" };
            t["Editable firm template"] = new[] { "可編輯的券商範本", "編集可能なファーム用テンプレート", "편집 가능한 펌 템플릿" };
            t["Cons"] = new[] { "一致", "一貫", "일관" };
            t["Consistency advisory · not a broker guarantee"] = new[] { "一致性參考提示 · 非券商保證", "一貫性の参考情報 · ブローカーの保証ではありません", "일관성 참고 안내 · 브로커의 보증이 아님" };
            t["Account risk / template / history"] = new[] { "帳戶風控 / 範本 / 歷史", "口座リスク / テンプレート / 履歴", "계좌 리스크 / 템플릿 / 기록" };
            t["OFF cancels owned entries, retains exits · Re-follow explicit / only when clean · ATM OFF may be unprotected · Local guards only"] = new[] { "OFF 會取消自有進場單、保留出場單 · 重新跟單需明確操作 / 僅在乾淨狀態下 · ATM OFF 可能無保護 · 僅限本機防護", "OFF は自己の新規注文を取消し、決済注文は維持 · 再フォローは明示操作 / クリーンな場合のみ · ATM OFF は保護なしとなる可能性あり · ローカルガードのみ", "OFF는 자체 진입 주문을 취소하고 청산 주문은 유지 · 재팔로우는 명시적 / 정상 상태일 때만 · ATM OFF는 보호되지 않을 수 있음 · 로컬 가드만 적용" };
            t["Clear log"] = new[] { "清除日誌", "ログをクリア", "로그 지우기" };
            t["Clear this log view (does not affect settings, orders or saved latches)"] = new[] { "清除此日誌檢視（不影響設定、委託單或已儲存的鎖存）", "このログ表示をクリア（設定・注文・保存済みラッチには影響しません）", "이 로그 보기 지우기(설정, 주문, 저장된 래치에는 영향 없음)" };
            t["Demo / not broker data"] = new[] { "示範 / 非券商資料", "デモ / ブローカーデータではありません", "데모 / 브로커 데이터 아님" };
            t["Highlight at least one follower account first"] = new[] { "請先選取至少一個跟單帳戶", "先にフォロワー口座を1つ以上選択してください", "먼저 팔로워 계좌를 하나 이상 선택하세요" };
            t["Enter a plain amount like 1000 (0 = off); no commas, signs or text"] = new[] { "請輸入純數字金額，例如 1000（0 = 關閉）；不可含逗號、符號或文字", "1000 のような数字のみの金額を入力（0 = オフ）。カンマ・符号・文字は不可", "1000처럼 숫자만 입력하세요 (0 = 끔). 쉼표, 부호, 문자는 사용할 수 없습니다" };
            t["ATM value must be on or off"] = new[] { "ATM 值必須為開啟或關閉", "ATM の値はオンまたはオフにしてください", "ATM 값은 켜짐 또는 꺼짐이어야 합니다" };
            t["Unknown bulk field"] = new[] { "未知的批次欄位", "不明な一括設定フィールド", "알 수 없는 일괄 설정 필드" };
            t["No leader row to copy from"] = new[] { "沒有可供複製的主帳戶列", "コピー元のリーダー行がありません", "복사할 리더 행이 없습니다" };
            t["No follower accounts to update"] = new[] { "沒有可更新的跟單帳戶", "更新対象のフォロワー口座がありません", "업데이트할 팔로워 계좌가 없습니다" };
            t["Leader Tgt / DLL are not valid amounts"] = new[] { "主帳戶的 Tgt / DLL 不是有效金額", "リーダーの Tgt / DLL が有効な金額ではありません", "리더의 Tgt / DLL이 유효한 금액이 아닙니다" };
            t["Copied leader Tgt / DLL / ATM to followers (one-time); Ratio and ticks unchanged. Edit any row to fine-tune."] = new[] { "已將主帳戶的 Tgt / DLL / ATM 複製到跟單帳戶（僅一次）；比例與跳動點數未變更。可編輯任一列進行微調。", "リーダーの Tgt / DLL / ATM をフォロワーにコピーしました（1回のみ）。比率とティックは変更なし。任意の行を編集して微調整できます。", "리더의 Tgt / DLL / ATM을 팔로워에 복사했습니다 (1회성). 비율과 틱은 변경되지 않았습니다. 행을 편집하여 세부 조정할 수 있습니다." };
            t["Mixed CCY"] = new[] { "混合 CCY", "CCY 混在", "CCY 혼합" };
            t["Error — guarded pause; verify exposure manually"] = new[] { "錯誤 — 保護性暫停；請手動確認持倉風險", "エラー — ガード付き一時停止。エクスポージャーを手動で確認してください", "오류 — 보호 일시정지; 노출 포지션을 수동으로 확인하세요" };
            t["Already managing a session. Stop while flat first."] = new[] { "已在管理一個工作階段。請先於持倉歸零後停止。", "すでにセッションを管理中。先にフラット後に停止してください。", "이미 세션을 관리 중입니다. 먼저 청산 후 중지하세요." };
            t["Start refused: select unlocked, valid followers."] = new[] { "請選擇未鎖定且設定有效的跟單帳戶。", "ロックされていない有効なフォロワーを選択してください。", "잠금이 해제된 유효한 팔로워 계좌를 선택하세요." };
            t["Start refused: all selected accounts must be connected."] = new[] { "所有所選帳戶均須已連線。", "選択した全口座を接続してください。", "선택한 모든 계좌가 연결되어 있어야 합니다." };
            t["Start refused: another copier window owns one of these accounts."] = new[] { "另一個跟單視窗正在管理其中一個帳戶。", "別のコピー画面が対象口座を管理しています。", "다른 복사 창에서 선택한 계좌 중 하나를 관리하고 있습니다." };
            t["Start superseded by guard"] = new[] { "開始已被防護取代", "開始はガードにより置き換えられました", "시작이 가드에 의해 대체됨" };
            t["Ambiguous provider order identity / transition — no catch-up, manual recovery required"] = new[] { "供應端委託單身分／狀態轉換不明確 — 不補單，需人工處理", "プロバイダーの注文識別／遷移が曖昧 — キャッチアップなし、手動での復旧が必要", "제공자 주문 식별/전환이 모호함 — 캐치업 없음, 수동 복구 필요" };
            t["Invalid / unsupported leader order — entries blocked"] = new[] { "無效／不支援的主帳戶委託單 — 已封鎖進場", "無効／未対応のリーダー注文 — エントリーをブロック", "유효하지 않거나 지원되지 않는 리더 주문 — 진입 차단" };
            t["Leader disconnected — no catch-up"] = new[] { "主帳戶已斷線 — 不補單", "リーダー切断 — キャッチアップなし", "리더 연결 끊김 — 캐치업 없음" };
            t["Session history bound reached — guarded pause; stop flat and restart."] = new[] { "已達工作階段歷史上限 — 保護性暫停；請於持倉歸零後停止並重新啟動。", "セッション履歴の上限に到達 — ガード付き一時停止。フラット後に停止して再起動してください。", "세션 기록 한도 도달 — 보호 일시정지; 청산 후 중지하고 다시 시작하세요." };
            t["Oversize follower quantity"] = new[] { "跟單帳戶數量過大", "フォロワー数量が過大", "팔로워 수량 초과" };
            t["Unsupported leader action / type / OCO / time-in-force transition — submitted order unchanged; manual recovery required"] = new[] { "不支援的主帳戶動作／類型／OCO／有效期限轉換 — 已送出的委託單未變更；需人工處理", "未対応のリーダーのアクション／種別／OCO／有効期限の遷移 — 送信済み注文は変更なし。手動での復旧が必要", "지원되지 않는 리더 동작/유형/OCO/유효 기간 전환 — 제출된 주문은 변경되지 않음; 수동 복구 필요" };
            t["Exposure ledger overflow"] = new[] { "風險部位紀錄溢位", "エクスポージャー台帳のオーバーフロー", "노출 원장 오버플로" };
            t["Position / owned execution mismatch — no adoption"] = new[] { "持倉與自有成交不符 — 不接管", "ポジションと自己の約定が不一致 — 引き継ぎなし", "포지션과 자체 체결 불일치 — 인수 안 함" };
            t["Unknown / opposite exposure — exit adoption blocked"] = new[] { "未知／反向持倉 — 已封鎖出場接管", "不明／反対方向のエクスポージャー — 決済の引き継ぎをブロック", "알 수 없거나 반대 방향의 노출 — 청산 인수 차단" };
            t["Unknown excess position — protect owned subset only"] = new[] { "未知的超額持倉 — 僅保護自有部分", "不明な超過ポジション — 自己保有分のみ保護", "알 수 없는 초과 포지션 — 자체 보유분만 보호" };
            t["Ambiguous reversal blocked"] = new[] { "不明確的反轉已封鎖", "曖昧な反転をブロック", "모호한 반전 차단" };
            t["provider call"] = new[] { "供應端呼叫", "プロバイダー呼び出し", "제공자 호출" };
            t["Disconnected — no catch-up"] = new[] { "已斷線 — 不補單", "切断 — キャッチアップなし", "연결 끊김 — 캐치업 없음" };
            t["Exit could not obtain closable exposure within 10s — review protection"] = new[] { "出場單在 10 秒內無法取得可平倉的持倉 — 請檢查保護", "決済が10秒以内に決済可能なエクスポージャーを取得できませんでした — 保護を確認してください", "청산이 10초 내에 청산 가능한 노출을 확보하지 못함 — 보호 상태를 확인하세요" };
            t["Unsupported order type"] = new[] { "不支援的委託單類型", "未対応の注文種別", "지원되지 않는 주문 유형" };
            t["Disconnected — protection may be stale"] = new[] { "已斷線 — 保護可能已過期", "切断 — 保護が古い可能性あり", "연결 끊김 — 보호가 오래되었을 수 있음" };
            t["Ambiguous flat Position conflicts with owned executions — existing exit left unchanged; manual reconciliation required, coverage unverified"] = new[] { "不明確的持倉為零與自有成交衝突 — 現有出場單維持不變；需人工核對，無法確認已有保護", "曖昧なフラット Position が自己の約定と矛盾 — 既存の決済注文は変更なし。手動での照合が必要、保護は確認できません", "모호한 청산 Position이 자체 체결과 충돌 — 기존 청산 주문은 변경되지 않음; 수동 대조 필요, 보호 여부를 확인할 수 없음" };
            t["Cancel working order"] = new[] { "取消掛單", "待機中の注文をキャンセル", "대기 주문 취소" };
            t["Flat Position conflicts with owned executions — exits cancelled to prevent reversal; review protection"] = new[] { "持倉為零與自有成交衝突 — 為防止反轉已取消出場單；請檢查保護", "フラット Position が自己の約定と矛盾 — 反転防止のため決済注文をキャンセル。保護を確認してください", "청산 Position이 자체 체결과 충돌 — 반전 방지를 위해 청산 주문이 취소됨; 보호 상태를 확인하세요" };
            t["Unknown follower order activity — no adoption / manual review"] = new[] { "未知的跟單帳戶委託單活動 — 不接管／需人工檢查", "不明なフォロワー注文アクティビティ — 引き継ぎなし／手動確認", "알 수 없는 팔로워 주문 활동 — 인수 안 함/수동 검토" };
            t["Follower provider identity transition ambiguous — captured fill evidence retained, manual recovery required"] = new[] { "跟單帳戶供應端身分轉換不明確 — 已保留擷取的成交證據，需人工處理", "フォロワーのプロバイダー識別の遷移が曖昧 — 取得済み約定証跡は保持、手動での復旧が必要", "팔로워 제공자 식별 전환이 모호함 — 수집된 체결 증거 보존, 수동 복구 필요" };
            t["Follower execution metadata divergence — manual recovery required"] = new[] { "跟單帳戶成交中繼資料偏離 — 需人工處理", "フォロワーの約定メタデータが乖離 — 手動での復旧が必要", "팔로워 체결 메타데이터 불일치 — 수동 복구 필요" };
            t["Follower terminal-state evidence divergence — older active state cannot revoke terminal acknowledgement; manual recovery required"] = new[] { "跟單帳戶終態證據偏離 — 較舊的有效狀態無法撤銷終態確認；需人工處理", "フォロワーの最終状態の証跡が乖離 — 古いアクティブ状態では最終状態の確認を取り消せません。手動での復旧が必要", "팔로워 최종 상태 증거 불일치 — 이전 활성 상태로는 최종 상태 확인을 철회할 수 없음; 수동 복구 필요" };
            t["OCO multiple exits filled — durable divergence lock; provider atomicity not guaranteed, manual recovery required"] = new[] { "OCO 多筆出場單已成交 — 持久性偏離鎖定；供應端不保證原子性，需人工處理", "OCO の複数の決済注文が約定 — 永続的な乖離ロック。プロバイダーの原子性は保証されません、手動での復旧が必要", "OCO 복수 청산 주문 체결 — 영구 불일치 잠금; 제공자의 원자성은 보장되지 않음, 수동 복구 필요" };
            t["Cancel OCO sibling"] = new[] { "取消 OCO 關聯單", "OCO の対となる注文をキャンセル", "OCO 연결 주문 취소" };
            t["Protective exit terminal with uncovered exposure — manual review required"] = new[] { "保護性出場單已終結但仍有未受保護的持倉 — 需人工檢查", "保護的な決済注文が終了したがエクスポージャーが未カバー — 手動での確認が必要", "보호 청산 주문이 종료되었으나 보호되지 않는 노출 존재 — 수동 검토 필요" };
            t["Entry fill arrived AFTER the leader exit was ignored as 'nothing to close' — no copied exit covers it; manual recovery required; coverage not established"] = new[] { "進場成交在主帳戶出場單被視為「無可平倉」而忽略「之後」才出現 — 沒有任何已複製的出場單涵蓋它；需人工處理；無法確認已有保護", "エントリー約定がリーダーの決済が「決済対象なし」として無視された「後」に到着 — コピーされた決済注文でカバーされていません。手動での復旧が必要、保護は確認できません", "진입 체결이 리더 청산이 '청산할 것 없음'으로 무시된 '후'에 도착 — 복사된 청산 주문이 이를 보호하지 않음; 수동 복구 필요; 보호 여부를 확인할 수 없음" };
            t["Late uncovered entry fill after exit completion — manual recovery required; coverage not established"] = new[] { "出場完成後出現遲到且未受保護的進場成交 — 需人工處理；無法確認已有保護", "決済完了後に遅れて未カバーのエントリー約定が発生 — 手動での復旧が必要、保護は確認できません", "청산 완료 후 늦게 보호되지 않은 진입 체결 발생 — 수동 복구 필요; 보호 여부를 확인할 수 없음" };
            t["Follower order rejected — review protection"] = new[] { "跟單帳戶委託單被拒 — 請檢查保護", "フォロワー注文が拒否されました — 保護を確認してください", "팔로워 주문 거부됨 — 보호 상태를 확인하세요" };
            t["Awaiting provider flat / order confirmation"] = new[] { "等待供應端的平倉／委託單確認", "プロバイダーのフラット／注文確認を待機中", "제공자의 청산/주문 확인 대기 중" };
            t["Flatten unconfirmed — no concurrent recovery exits authorized; verify provider state manually before explicit abandonment"] = new[] { "平倉未獲確認 — 不授權任何並行的復原出場單；明確放棄前請手動確認供應端狀態", "全決済が未確認 — 並行する復旧用決済注文は許可されません。明示的に放棄する前にプロバイダーの状態を手動で確認してください", "청산 미확인 — 동시 복구 청산 주문은 허용되지 않음; 명시적으로 포기하기 전에 제공자 상태를 수동으로 확인하세요" };
            t["Unknown follower order / terminal fill evidence — no adoption; manual recovery required"] = new[] { "未知的跟單帳戶委託單／終態成交證據 — 不接管；需人工處理", "不明なフォロワー注文／最終約定の証跡 — 引き継ぎなし、手動での復旧が必要", "알 수 없는 팔로워 주문/최종 체결 증거 — 인수 안 함; 수동 복구 필요" };
            t["Provider wrapper diverges from captured order / fill evidence — reservations retained; manual recovery required"] = new[] { "供應端封裝物件與擷取的委託單／成交證據不一致 — 保留預留量；需人工處理", "プロバイダーのラッパーが取得済みの注文／約定証跡と乖離 — 予約を保持、手動での復旧が必要", "제공자 래퍼가 수집된 주문/체결 증거와 불일치 — 예약 유지; 수동 복구 필요" };
            t["Position diverges from owned execution ledger — manual recovery required"] = new[] { "持倉與自有成交紀錄偏離 — 需人工處理", "ポジションが自己の約定台帳と乖離 — 手動での復旧が必要", "포지션이 자체 체결 원장과 불일치 — 수동 복구 필요" };
            t["Cancel entry (OFF)"] = new[] { "取消進場單（OFF）", "エントリーをキャンセル（OFF）", "진입 주문 취소 (OFF)" };
            t["GUARDED PAUSE — no new entries; existing lifecycle + new exits still managed"] = new[] { "保護性暫停 — 不再新增進場；既有生命週期與新的出場單仍會管理", "ガード付き一時停止 — 新規エントリーなし。既存のライフサイクルと新規決済は引き続き管理", "보호 일시정지 — 신규 진입 없음; 기존 수명주기와 신규 청산은 계속 관리됨" };
            t["Paused NEW entries. Working entries may still fill; new exits and changes/cancels remain mirrored. Flatten explicitly to remove exposure."] = new[] { "已暫停新進場。掛單進場仍可能成交；新的出場單與修改／取消仍會同步鏡射。請明確執行平倉以移除持倉風險。", "新規エントリーを一時停止。待機中のエントリーは約定する可能性があります。新規決済と変更／キャンセルは引き続きミラーされます。エクスポージャーを解消するには明示的に全決済してください。", "신규 진입을 일시정지했습니다. 대기 중인 진입은 체결될 수 있으며, 신규 청산과 변경/취소는 계속 미러링됩니다. 노출을 제거하려면 명시적으로 청산하세요." };
            t["GUARDED PAUSE — stop blocked until owned executions reconcile flat / no working orders"] = new[] { "保護性暫停 — 在自有成交對帳為持倉歸零／無掛單前，禁止停止", "ガード付き一時停止 — 自己の約定がフラット／待機注文なしで照合されるまで停止をブロック", "보호 일시정지 — 자체 체결이 청산/대기 주문 없음으로 대조될 때까지 중지가 차단됨" };
            t["Stop refused: unresolved execution / order evidence. Manual reconciliation required; coverage is not guaranteed."] = new[] { "已拒絕停止：存在未解決的成交／委託單證據。需人工核對；不保證已有保護。", "停止を拒否: 未解決の約定／注文の証跡があります。手動での照合が必要。保護は保証されません。", "중지 거부: 해결되지 않은 체결/주문 증거가 있습니다. 수동 대조 필요; 보호는 보장되지 않습니다." };
            t["Flatten blocked: another copier owns an account in this scope."] = new[] { "已封鎖平倉：另一個跟單程式擁有此範圍內的帳戶。", "全決済をブロック: この範囲内の口座を別のコピーが所有しています。", "청산 차단: 다른 복사 프로그램이 이 범위의 계좌를 소유하고 있습니다." };
            t["Flatten leader blocked: other managed followers still have exposure/working orders. Include all managed followers or flatten followers first."] = new[] { "已封鎖主帳戶平倉：其他受管理的跟單帳戶仍有持倉／掛單。請納入所有受管理的跟單帳戶，或先平倉跟單帳戶。", "リーダーの全決済をブロック: 他の管理対象フォロワーにまだエクスポージャー／待機注文があります。管理対象のフォロワーをすべて含めるか、先にフォロワーを全決済してください。", "리더 청산 차단: 다른 관리 대상 팔로워에 아직 노출/대기 주문이 있습니다. 관리 대상 팔로워를 모두 포함하거나 팔로워를 먼저 청산하세요." };
            t["Request threw — provider acceptance unknown"] = new[] { "請求拋出例外 — 供應端是否已接受未知", "リクエストが例外をスロー — プロバイダーの受理は不明", "요청에서 예외 발생 — 제공자 수락 여부를 알 수 없음" };
            t[": Flatten "] = new[] { "：平倉 ", ": 全決済 ", ": 청산 " };
            t["Flatten refused: copier is stopped; no request was sent."] = new[] { "已拒絕平倉：跟單已停止；未送出任何請求。", "全決済を拒否: コピーは停止中。リクエストは送信されていません。", "청산 거부: 복사가 중지되었습니다. 요청은 전송되지 않았습니다." };
            t["Manual flatten abandonment — entries locked; only explicit leader exits managed, no autonomous protection / provider guarantee"] = new[] { "手動平倉已放棄——進場已鎖定；僅管理主帳戶明確的出場，無自主保護／供應端保證", "手動フラット化を放棄——エントリーはロック中；リーダーの明示的な決済のみ管理、自律的な保護／プロバイダー保証なし", "수동 청산 포기 — 진입 잠김; 리더의 명시적 청산만 관리, 자율 보호/제공자 보증 없음" };
            t["Close refused: owned executions / orders unresolved; callbacks and ownership retained. Resolve manually before closing."] = new[] { "拒絕關閉：自有成交／委託尚未解決；回呼與所有權仍保留。請先手動處理後再關閉。", "クローズを拒否：自己の約定／注文が未解決；コールバックと所有権は保持。クローズ前に手動で解決してください。", "닫기 거부: 소유한 체결/주문이 미해결; 콜백과 소유권 유지. 닫기 전에 수동으로 해결하십시오." };
            t["Refresh blocked while managing a session."] = new[] { "管理工作階段期間無法重新整理。", "セッション管理中は更新できません。", "세션 관리 중에는 새로고침할 수 없습니다." };
            t["Settings NOT saved: correct invalid per-account Ratio / row values first."] = new[] { "設定未儲存：請先修正各帳戶無效的比例／列數值。", "設定は保存されていません：口座ごとの無効な比率／行の値を先に修正してください。", "설정이 저장되지 않았습니다: 계좌별 잘못된 비율/행 값을 먼저 수정하십시오." };
            t["Settings saved; startup stays disarmed."] = new[] { "設定已儲存；啟動維持未武裝狀態。", "設定を保存しました；起動時は非アーム状態のまま。", "설정이 저장되었습니다; 시작 시 비무장 상태 유지." };
            t["Settings / enabled edits blocked during session. Pause per account or stop when flat first."] = new[] { "工作階段期間無法編輯設定／啟用狀態。請先依帳戶暫停，或於持倉歸零後停止。", "セッション中は設定／有効化の編集不可。先に口座ごとに一時停止するか、フラット後に停止してください。", "세션 중에는 설정/활성화 편집이 차단됩니다. 먼저 계좌별로 일시정지하거나 청산 후 중지하십시오." };
            t["Start refused: unresolved inline validation error."] = new[] { "拒絕開始：尚有未解決的內嵌驗證錯誤。", "開始を拒否：未解決のインライン検証エラーがあります。", "시작 거부: 해결되지 않은 인라인 검증 오류가 있습니다." };
            t["Start blocked: settings persistence error. Review / reset while disarmed."] = new[] { "開始已封鎖：設定持久化錯誤。請於未武裝狀態下檢視／重設。", "開始をブロック：設定の永続化エラー。非アーム状態で確認／リセットしてください。", "시작 차단: 설정 저장 오류. 비무장 상태에서 검토/초기화하십시오." };
            t["Unknown exact instrument."] = new[] { "商品不明確。", "銘柄を特定できません。", "정확한 종목을 알 수 없습니다." };
            t["Enable at least one unpaused follower."] = new[] { "請至少啟用一個未暫停的跟單帳戶。", "一時停止中でないフォロワーを少なくとも1つ有効にしてください。", "일시정지되지 않은 팔로워를 하나 이상 활성화하십시오." };
            t["Invalid finite settings or risk-latched follower. Review Settings / confirmed reset."] = new[] { "有限數值設定無效，或跟單帳戶已觸發風控鎖存。請檢視設定／確認後重設。", "有限値の設定が無効、またはリスクラッチ中のフォロワーがあります。設定を確認／確認付きリセットしてください。", "유한 값 설정이 잘못되었거나 리스크 래치된 팔로워가 있습니다. 설정을 검토/확인 후 초기화하십시오." };
            t["Use global guarded pause for leader."] = new[] { "請對主帳戶使用全域保護性暫停。", "リーダーにはグローバルのガード付き一時停止を使用してください。", "리더에는 전체 보호 일시정지를 사용하십시오." };
            t["Select accounts first."] = new[] { "請先選取帳戶。", "先に口座を選択してください。", "먼저 계좌를 선택하십시오." };
            t["Stop flat before risk edits. Active engine uses immutable settings snapshots."] = new[] { "請在平倉後停止跟單，再修改風控設定。運行期間使用已固定的設定。", "決済して停止した後にリスク設定を変更してください。稼働中の設定は固定されています。", "청산 후 복사를 중지한 다음 위험 설정을 수정하세요. 실행 중에는 설정이 고정됩니다." };
            t["Flat: no account."] = new[] { "平倉：無帳戶。", "決済：口座なし。", "청산: 계좌 없음." };
            t["No accounts in flatten scope."] = new[] { "平倉範圍內沒有帳戶。", "全決済の対象範囲に口座がありません。", "청산 범위에 계좌가 없습니다." };
            t["Flatten: exact instrument unknown."] = new[] { "平倉：商品不明確。", "全決済：銘柄を特定できません。", "청산: 정확한 종목을 알 수 없습니다." };
            t["Account list changed — will refresh when you finish editing."] = new[] { "帳戶清單已變更——將於編輯完成後重新整理。", "口座リストが変更されました——編集完了後に更新します。", "계좌 목록이 변경되었습니다 — 편집이 끝나면 새로고침합니다." };
            t["History required"] = new[] { "需要歷史資料", "履歴が必要", "기록 필요" };
            t["Settings invalid"] = new[] { "設定無效", "設定が無効", "설정 오류" };
            t["Telemetry invalid"] = new[] { "遙測資料無效", "テレメトリが無効", "텔레메트리 오류" };
            t["Daily loss"] = new[] { "每日虧損", "日次損失", "일일 손실" };
            t["Drawdown floor"] = new[] { "回撤底線", "ドローダウン下限", "드로다운 하한" };
            t["Unknown risk field"] = new[] { "未知的風控欄位", "不明なリスク項目", "알 수 없는 리스크 필드" };
            t["Invalid risk value"] = new[] { "風控值無效", "無効なリスク値", "잘못된 리스크 값" };
            t["Correct the highlighted risk values before Apply."] = new[] { "套用前請先修正標示的風控值。", "適用前にハイライトされたリスク値を修正してください。", "적용 전에 강조 표시된 리스크 값을 수정하십시오." };
            t["Every number must be finite; ratio / max quantity positive; monetary guards nonnegative."] = new[] { "所有數值必須為有限值；比例／最大數量須為正數；金額防護須為非負數。", "すべての数値は有限値であること；比率／最大数量は正の数；金額ガードは非負であること。", "모든 숫자는 유한 값이어야 합니다; 비율/최대 수량은 양수; 금액 가드는 음수가 아니어야 합니다." };
            t["Supply positive confirmed high-water and trail distance first."] = new[] { "請先提供正數的已確認高水位與追蹤距離。", "先に正の確認済みハイウォーターとトレール距離を指定してください。", "먼저 양수의 확인된 고점과 트레일 거리를 입력하십시오." };
            t["Unsupported settings version"] = new[] { "不支援的設定版本", "未対応の設定バージョン", "지원되지 않는 설정 버전" };
            t["Persisted lock"] = new[] { "已持久化的鎖定", "永続化されたロック", "저장된 잠금" };
            t["Invalid finite settings: "] = new[] { "有限數值設定無效： ", "有限値の設定が無効： ", "잘못된 유한 값 설정: " };
            t["Duplicate account settings"] = new[] { "帳戶設定重複", "口座設定が重複", "계좌 설정 중복" };
            t["Invalid latch journal"] = new[] { "鎖存日誌無效", "無効なラッチジャーナル", "잘못된 래치 저널" };
            t["\nSource PT "] = new[] { "\n來源 PT ", "\nソース PT ", "\n출처 PT " };
            t["\nSource: propfirmsdrama.com/full-comparison/ — 2026-10-02; TPT 2026-08-31. Verify current firm rules. Funded/eval stages differ; scaling may lower cap.\nDD amount is NOT an absolute equity floor. Con"] = new[] { "\n來源：propfirmsdrama.com/full-comparison/ — 2026-10-02；TPT 2026-08-31。請核對最新的公司規則。資助／評估階段不同；規模擴增可能降低上限。\nDD 金額並非絕對權益底線。Con", "\nソース：propfirmsdrama.com/full-comparison/ — 2026-10-02；TPT 2026-08-31。最新のファーム規則を確認すること。ファンデッド／評価の段階で異なる；スケーリングで上限が下がる場合あり。\nDD 金額は絶対的な資産下限ではありません。Con", "\n출처: propfirmsdrama.com/full-comparison/ — 2026-10-02; TPT 2026-08-31. 최신 회사 규정을 확인하십시오. 펀디드/평가 단계에 따라 다름; 스케일링으로 한도가 낮아질 수 있음.\nDD 금액은 절대적인 자산 하한이 아닙니다. Con" };
            t["No followers selected."] = new[] { "未選取跟單帳戶。", "フォロワーが選択されていません。", "선택된 팔로워가 없습니다." };
            t["Dry run cannot be changed while a session is attached; stop flat first."] = new[] { "工作階段連線期間無法變更 Dry run（試運行）；請先於持倉歸零後停止。", "セッション接続中は Dry run（ドライラン）を変更できません；先にフラット後に停止してください。", "세션이 연결된 동안에는 Dry run(드라이런)을 변경할 수 없습니다; 먼저 청산 후 중지하십시오." };
            t["Activity detected while arming. Start again only when flat."] = new[] { "武裝期間偵測到活動。請僅在持倉歸零時再次開始。", "アーム中にアクティビティを検出しました。フラットのときのみ再度開始してください。", "무장 중 활동이 감지되었습니다. 청산 상태일 때만 다시 시작하십시오." };
            t["Risk guard latched at start; review telemetry/baseline."] = new[] { "啟動時風控防護已鎖存；請檢視遙測資料／基準值。", "開始時にリスクガードがラッチされました；テレメトリ／ベースラインを確認してください。", "시작 시 리스크 가드가 래치되었습니다; 텔레메트리/기준값을 검토하십시오." };
            t[" UNPROTECTED (no protective exit working) — check NinjaTrader now and place or flatten by hand; this copier will not create it"] = new[] { " 未受保護（無保護出場單在運作）——請立即檢查 NinjaTrader，並手動掛出保護單或平倉；本跟單程式不會自行建立", " 保護なし（保護決済注文が稼働していません）——今すぐ NinjaTrader を確認し、手動で注文を出すか全決済してください；このコピー機能は自動では作成しません", " 보호 없음(작동 중인 보호 청산 주문 없음) — 지금 NinjaTrader를 확인하고 수동으로 주문하거나 청산하십시오; 이 복사기는 자동으로 생성하지 않습니다" };
            t["provider dispatcher stopped; call was NOT sent"] = new[] { "供應端調度器已停止；該呼叫未送出", "プロバイダーのディスパッチャーが停止；呼び出しは送信されませんでした", "제공자 디스패처 중지됨; 호출이 전송되지 않았습니다" };
            t["entry not sent: an earlier provider call for this account failed"] = new[] { "進場單未送出：此帳戶先前的供應端呼叫已失敗", "エントリー未送信：この口座で先行するプロバイダー呼び出しが失敗", "진입 미전송: 이 계좌의 이전 제공자 호출이 실패함" };
            t["Confirmed flat"] = new[] { "已確認平倉", "フラット確認済み", "청산 확인됨" };
            t["Protective coverage unknown — requested, provider acceptance unconfirmed; no retry / chase"] = new[] { "保護狀況不明——已提出請求，供應端是否接受未確認；不重試／不追單", "保護の状況は不明——要求済み、プロバイダーの受理は未確認；再試行／追随なし", "보호 상태 불명 — 요청됨, 제공자 수락 미확인; 재시도/추격 없음" };
            t["OFF — cancellation pending"] = new[] { "OFF——取消待處理", "OFF——キャンセル保留中", "OFF — 취소 대기 중" };
            t["OFF / exits managed"] = new[] { "OFF／出場管理中", "OFF／決済管理中", "OFF / 청산 관리 중" };
            t["Paused / exits managed"] = new[] { "已暫停／出場管理中", "一時停止中／決済管理中", "일시정지됨 / 청산 관리 중" };
            t["DISARMED — explicit Start required"] = new[] { "未武裝——須明確按下開始", "非アーム——明示的な開始が必要", "비무장 — 명시적인 시작 필요" };
            t["FLATTEN requested — new entries blocked; verify flat status"] = new[] { "已要求平倉——新進場已封鎖；請確認持倉歸零狀態", "全決済を要求——新規エントリーはブロック；フラット状態を確認してください", "청산 요청됨 — 신규 진입 차단; 청산 상태를 확인하십시오" };
            t["Manually abandoned after provider reconciliation; late close risk remains"] = new[] { "供應端對帳後已手動放棄；仍有延遲平倉風險", "プロバイダーの照合後に手動で放棄；遅延クローズのリスクが残ります", "제공자 대조 후 수동으로 포기됨; 지연 청산 위험이 남아 있음" };
            t["Daily target"] = new[] { "每日目標", "日次目標", "일일 목표" };
            t[" must be a plain amount like 1000 (0 = off): no commas, signs or text"] = new[] { " 必須為純數字金額，例如 1000（0＝關閉）：不可含逗號、正負號或文字", " は1000のような数値のみの金額にしてください（0＝オフ）：カンマ、符号、文字は不可", " 은(는) 1000과 같은 숫자만의 금액이어야 합니다 (0 = 끔): 쉼표, 부호, 문자 불가" };
            t["Max contracts must be a whole number >= 1"] = new[] { "最大合約數必須為 ≥ 1 的整數", "最大契約数は1以上の整数にしてください", "최대 계약 수는 1 이상의 정수여야 합니다" };
            t["Ratio must be a plain positive number like 1 or 0.5: no commas, signs or text"] = new[] { "比例必須為純正數，例如 1 或 0.5：不可含逗號、正負號或文字", "比率は1や0.5のような数値のみの正の数にしてください：カンマ、符号、文字は不可", "비율은 1 또는 0.5와 같은 숫자만의 양수여야 합니다: 쉼표, 부호, 문자 불가" };
            t["Max must be a whole number >= 1"] = new[] { "最大值必須為 ≥ 1 的整數", "Max は1以上の整数にしてください", "Max는 1 이상의 정수여야 합니다" };
            t["Close blocked: copier still manages positions / working orders. Guarded pause keeps exits managed. Flatten or resolve the selected instrument, then Stop when flat."] = new[] { "關閉已封鎖：跟單程式仍在管理持倉／掛單。保護性暫停會持續管理出場。請先平倉或處理所選商品，再於持倉歸零後停止。", "クローズをブロック：コピー機能がまだポジション／待機中の注文を管理しています。ガード付き一時停止は決済の管理を継続します。選択した銘柄を全決済または解決してから、フラット後に停止してください。", "닫기 차단: 복사기가 아직 포지션/대기 주문을 관리 중입니다. 보호 일시정지는 청산 관리를 유지합니다. 선택한 종목을 청산하거나 해결한 후 청산 후 중지하십시오." };
            t["Local risk controls"] = new[] { "本機風控", "ローカルリスク管理", "로컬 리스크 관리" };
            t["All values editable. Zero monetary limits = OFF. Values in account denomination. No compliance guarantee, no historical high inferred. Batch overwrites the shown settings on every selected account."] = new[] { "所有數值皆可編輯。金額上限為零＝OFF。數值以帳戶幣別計。不保證合規，不推斷歷史高點。批次會以顯示的設定覆寫每個所選帳戶。", "すべての値を編集可能。金額上限が0＝OFF。値は口座の通貨単位。コンプライアンスは保証されず、過去の高値は推定しません。一括適用は表示中の設定を選択した全口座に上書きします。", "모든 값을 편집할 수 있습니다. 금액 한도 0 = OFF. 값은 계좌 통화 기준. 규정 준수를 보장하지 않으며 과거 고점을 추정하지 않습니다. 일괄 적용은 표시된 설정을 선택한 모든 계좌에 덮어씁니다." };
            t["Custom: confirm your absolute floor and maximum instrument quantity manually."] = new[] { "自訂：請手動確認您的絕對底線與商品最大數量。", "カスタム：絶対下限と銘柄の最大数量を手動で確認してください。", "사용자 지정: 절대 하한과 종목 최대 수량을 수동으로 확인하십시오." };
            t["Custom settings"] = new[] { "自訂設定", "カスタム設定", "사용자 지정 설정" };
            t["Explicitly apply optional / soft DLL if source has an amount"] = new[] { "若來源含金額，明確套用選用／軟性 DLL", "ソースに金額がある場合、任意／ソフト DLL を明示的に適用", "소스에 금액이 있으면 선택/소프트 DLL을 명시적으로 적용" };
            t["Load selected template into editable fields"] = new[] { "將所選範本載入可編輯欄位", "選択したテンプレートを編集可能なフィールドに読み込む", "선택한 템플릿을 편집 가능한 필드로 불러오기" };
            t["Source mini cap cannot be safely mapped. Set MaxContracts manually for your exact instrument / current scaling."] = new[] { "來源迷你上限無法安全對應。請依您的確切商品／目前縮放比例手動設定 MaxContracts。", "ソースのミニ上限は安全にマッピングできません。正確な銘柄／現在のスケーリングに合わせて MaxContracts を手動で設定してください。", "소스의 미니 한도는 안전하게 매핑할 수 없습니다. 정확한 종목/현재 스케일링에 맞게 MaxContracts를 수동으로 설정하십시오." };
            t["Manual quantity required"] = new[] { "需手動輸入數量", "数量の手動入力が必要", "수량 수동 입력 필요" };
            t["Daily target (local observed P&L)"] = new[] { "每日目標（本機觀察損益）", "日次目標（ローカル観測 P&L）", "일일 목표(로컬 관측 손익)" };
            t["Daily loss (positive amount)"] = new[] { "每日虧損（正數金額）", "日次損失（正の金額）", "일일 손실(양수 금액)" };
            t["Confirmed absolute equity floor"] = new[] { "已確認的絕對淨值下限", "確認済みの絶対エクイティ下限", "확인된 절대 자기자본 하한" };
            t["P&L telemetry baseline (editable)"] = new[] { "損益遙測基準值（可編輯）", "P&L テレメトリのベースライン（編集可）", "손익 텔레메트리 기준값(편집 가능)" };
            t["User / observed local high water"] = new[] { "使用者／本機觀察高水位", "ユーザー／ローカル観測の高値水準", "사용자/로컬 관측 최고 수위" };
            t["Max exact-instrument contracts"] = new[] { "確切商品最大合約數", "銘柄指定の最大契約数", "정확한 종목 기준 최대 계약 수" };
            t["Invalid value — retained until corrected; Apply is blocked."] = new[] { "數值無效——保留至修正為止；無法套用。", "無効な値 — 修正されるまで保持されます。適用はブロックされています。", "잘못된 값 — 수정될 때까지 유지되며 적용이 차단됩니다." };
            t["Enable LOCAL intraday high-water guard (not firm EOD calculation)"] = new[] { "啟用本機盤中高水位防護（非公司收盤後計算）", "ローカルのイントラデイ高値水準ガードを有効化（会社の EOD 計算ではありません）", "로컬 장중 최고 수위 가드 사용(회사 EOD 계산 아님)" };
            t["BestDay / TotalProfit are supplied history, used for consistency advisory only. To unlock a persisted latch use the separate confirmed reset while disarmed. Baseline is never automatically reset on re"] = new[] { "BestDay / TotalProfit 為提供的歷史資料，僅用於一致性參考。若要解除已持久化的鎖存，請在未啟用狀態下使用另外的確認重設。基準值不會於重新啟動時自動重設。", "BestDay / TotalProfit は提供された履歴であり、整合性の参考にのみ使用されます。永続化されたラッチを解除するには、解除状態で別の確認付きリセットを使用してください。ベースラインは再起動時に自動リセットされません。", "BestDay / TotalProfit은 제공된 이력이며 일관성 참고용으로만 사용됩니다. 유지된 래치를 해제하려면 비활성 상태에서 별도의 확인 리셋을 사용하십시오. 기준값은 재시작 시 자동으로 리셋되지 않습니다." };
            t["Invalid settings"] = new[] { "設定無效", "無効な設定", "잘못된 설정" };
            t["Reset hour outside 0–23"] = new[] { "重設時刻超出 0–23", "リセット時刻が 0–23 の範囲外", "리셋 시각이 0–23 범위를 벗어남" };
            t["Previously unreadable settings; preserve original files, restore a verified backup before restarting."] = new[] { "先前設定無法讀取；請保留原始檔案，並在重新啟動前還原已驗證的備份。", "以前に読み取れなかった設定です。元のファイルを保存し、再起動前に検証済みのバックアップを復元してください。", "이전에 읽을 수 없던 설정입니다. 원본 파일을 보존하고 재시작 전에 검증된 백업을 복원하십시오." };
            t["Trading-day settings (local observation)"] = new[] { "交易日設定（本機觀察）", "取引日設定（ローカル観測）", "거래일 설정(로컬 관측)" };
            t["Windows timezone ID (DST aware)"] = new[] { "Windows 時區 ID（支援日光節約時間）", "Windows タイムゾーン ID（DST 対応）", "Windows 시간대 ID(DST 지원)" };
            t["Reset boundary hour 0–23 (no automatic latch / baseline reset)"] = new[] { "重設分界時刻 0–23（不會自動重設鎖存／基準值）", "リセット境界時刻 0–23（ラッチ／ベースラインの自動リセットなし）", "리셋 경계 시각 0–23(래치/기준값 자동 리셋 없음)" };
            t["Confirm local day boundary"] = new[] { "確認本機日界線", "ローカルの日付境界を確認", "로컬 일 경계 확인" };
            t["Hour must be 0–23"] = new[] { "時刻須為 0–23", "時刻は 0–23 で指定", "시각은 0–23이어야 합니다" };
            t["Invalid trading-day setting"] = new[] { "交易日設定無效", "無効な取引日設定", "잘못된 거래일 설정" };
            t["Unlock requires selected instrument flat / no working orders."] = new[] { "解除鎖定須所選商品已平倉且無掛單。", "ロック解除には、選択した銘柄がフラットで待機中の注文がないことが必要です。", "잠금 해제에는 선택한 종목이 청산 상태이고 대기 주문이 없어야 합니다." };
            t["Current telemetry / floor / local high-water still blocks unlock."] = new[] { "目前遙測／下限／本機高水位仍禁止解除鎖定。", "現在のテレメトリ／下限／ローカル高値水準により、ロック解除は引き続きブロックされています。", "현재 텔레메트리/하한/로컬 최고 수위로 인해 잠금 해제가 계속 차단됩니다." };
            t["Cancel"] = new[] { "取消", "キャンセル", "취소" };
            t["BestDay / TotalProfit are supplied history, used for consistency advisory only. To unlock a persisted latch use the separate confirmed reset while disarmed. Baseline is never automatically reset on restart."] = new[] { "BestDay / TotalProfit 為提供的歷史資料，僅用於一致性參考。若要解除已持久化的鎖存，請在未啟用狀態下使用另外的確認重設。基準值不會於重新啟動時自動重設。", "BestDay / TotalProfit は提供された履歴であり、整合性の参考にのみ使用されます。永続化されたラッチを解除するには、解除状態で別の確認付きリセットを使用してください。ベースラインは再起動時に自動リセットされません。", "BestDay / TotalProfit은 제공된 이력이며 일관성 참고용으로만 사용됩니다. 유지된 래치를 해제하려면 비활성 상태에서 별도의 확인 리셋을 사용하십시오. 기준값은 재시작 시 자동으로 리셋되지 않습니다." };
            t["Apply"] = new[] { "套用", "適用", "적용" };
            t["Active"] = new[] { "啟用中", "有効", "활성" };
            t["Connected"] = new[] { "已連線", "接続", "연결됨" };
            t["Connecting"] = new[] { "連線中", "接続中", "연결 중" };
            t["Synthetic"] = new[] { "模擬", "シンセティック", "합성" };
            t["On"] = new[] { "開", "オン", "켬" };
            t["Follower"] = new[] { "跟單帳戶", "フォロワー", "팔로워" };
            t["Target"] = new[] { "目標", "目標", "목표" };
            t["Loss"] = new[] { "虧損", "損失", "손실" };
            t["ENGINE ERROR: {0} — entries blocked; coverage unverified, manual recovery required"] = new[] { "引擎錯誤：{0} — 已封鎖進場；無法確認已有保護，需人工處理", "エンジンエラー: {0} — エントリーをブロックしました。保護は確認できません。手動での復旧が必要", "엔진 오류: {0} — 진입 차단됨. 보호 여부를 확인할 수 없음, 수동 복구 필요" };
            t["{0}: ATM exit mirroring OFF — nonmarket exits skipped; market closes only. No native ATM clone / autonomous protection."] = new[] { "{0}：ATM 出場鏡像為 OFF — 略過非市價出場單；僅執行市價平倉。無原生 ATM 複製／自主保護。", "{0}: ATM 決済ミラーリングが OFF — 成行以外の決済はスキップされ、成行決済のみ実行されます。ネイティブ ATM のクローン／自律的な保護はありません。", "{0}: ATM 청산 미러링 OFF — 시장가 외 청산은 건너뛰며 시장가 청산만 실행됩니다. 네이티브 ATM 복제/자율 보호 없음." };
            t["COPYING — {0} / {1}"] = new[] { "跟單中 — {0} / {1}", "コピー中 — {0} / {1}", "복사 중 — {0} / {1}" };
            t["Start refused: {0}"] = new[] { "拒絕開始：{0}", "開始を拒否: {0}", "시작 거부됨: {0}" };
            t["Order error: {0}"] = new[] { "委託錯誤：{0}", "注文エラー: {0}", "주문 오류: {0}" };
            t["Manage error: {0}"] = new[] { "管理錯誤：{0}", "管理エラー: {0}", "관리 오류: {0}" };
            t["PROVIDER DISPATCH ERROR: {0}"] = new[] { "供應端派送錯誤：{0}", "プロバイダーのディスパッチエラー: {0}", "제공자 디스패치 오류: {0}" };
            t["PROVIDER COMPLETION ERROR: {0}"] = new[] { "供應端完成處理錯誤：{0}", "プロバイダーの完了処理エラー: {0}", "제공자 완료 처리 오류: {0}" };
            t["{0}: provider call failed while engine stopping: {1}"] = new[] { "{0}：引擎停止期間供應端呼叫失敗：{1}", "{0}: エンジン停止中にプロバイダー呼び出しが失敗: {1}", "{0}: 엔진 중지 중 제공자 호출 실패: {1}" };
            t["DRY RUN would send to {0}: {1}"] = new[] { "DRY RUN（試運行）將傳送至 {0}：{1}", "DRY RUN（ドライラン）: {0} に送信予定: {1}", "DRY RUN(드라이런) {0}(으)로 전송 예정: {1}" };
            t["Flatten {0}"] = new[] { "平倉 {0}", "全決済 {0}", "청산 {0}" };
            t["Change protective order to qty {0}"] = new[] { "將保護單數量變更為 {0}", "保護注文の数量を {0} に変更", "보호 주문 수량을 {0}(으)로 변경" };
            t["COPY {0} {1} {2} {3}"] = new[] { "跟單 {0} {1} {2} {3}", "コピー {0} {1} {2} {3}", "복사 {0} {1} {2} {3}" };
            t["{0}: leader exit ignored, nothing to close"] = new[] { "{0}：主帳戶出場已忽略，無可平倉部位", "{0}: リーダーの決済を無視、決済対象なし", "{0}: 리더 청산 무시됨, 청산할 대상 없음" };
            t["{0}: entry skipped, projected cap / floor quantity"] = new[] { "{0}：略過進場，預估數量達上限／下限", "{0}: エントリーをスキップ、予測数量が上限／下限に到達", "{0}: 진입 건너뜀, 예상 수량이 한도/하한에 도달" };
            t["Terminal fill quantity divergence — expected={0}, observed={1}; no makeup / chase, manual reconciliation required"] = new[] { "最終成交數量偏離 — 預期={0}，實際={1}；不補單／不追單，需人工對帳", "最終約定数量の乖離 — 期待={0}、観測={1}。補填／追随なし、手動での照合が必要", "최종 체결 수량 불일치 — 예상={0}, 관측={1}; 보충/추격 없음, 수동 대조 필요" };
            t["OCO cancellation unresolved: {0}"] = new[] { "OCO 取消未解決：{0}", "OCO のキャンセルが未解決: {0}", "OCO 취소 미해결: {0}" };
            t["Delayed exit error: {0}"] = new[] { "延遲出場錯誤：{0}", "遅延決済エラー: {0}", "지연 청산 오류: {0}" };
            t["Protection resize error: {0}"] = new[] { "保護單調整數量錯誤：{0}", "保護のサイズ変更エラー: {0}", "보호 크기 조정 오류: {0}" };
            t["{0} LOCK: {1}. Coverage not established; manual reconciliation may be required."] = new[] { "{0} 鎖定：{1}。無法確認已有保護；可能需要人工對帳。", "{0} ロック: {1}。保護は確認できません。手動での照合が必要になる場合があります。", "{0} 잠금: {1}. 보호 여부를 확인할 수 없음; 수동 대조가 필요할 수 있습니다." };
            t["{0} LOCK: {1}. Local guard only; coverage not established."] = new[] { "{0} 鎖定：{1}。僅為本機防護；無法確認已有保護。", "{0} ロック: {1}。ローカルガードのみ。保護は確認できません。", "{0} 잠금: {1}. 로컬 가드만 해당; 보호 여부를 확인할 수 없음." };
            t["{0}: Flat confirmed (position 0, nothing working) — OFF; re-follow explicitly to copy again"] = new[] { "{0}：已確認平倉（持倉 0，無掛單）— OFF；如需再次跟單，請明確重新跟隨", "{0}: フラット確認（ポジション 0、待機中の注文なし）— OFF。再度コピーするには明示的に再フォローしてください", "{0}: 청산 확인됨(포지션 0, 대기 주문 없음) — OFF; 다시 복사하려면 명시적으로 재팔로우하십시오" };
            t["Telemetry error: {0}"] = new[] { "遙測錯誤：{0}", "テレメトリエラー: {0}", "텔레메트리 오류: {0}" };
            t["Entry cancellation unresolved: {0}"] = new[] { "進場取消未解決：{0}", "エントリーのキャンセルが未解決: {0}", "진입 취소 미해결: {0}" };
            t["{0}: Follow refused — clean, connected, unlocked session required"] = new[] { "{0}：拒絕跟隨 — 需要乾淨、已連線且未鎖定的工作階段", "{0}: フォローを拒否 — クリーンで接続済み、ロックされていないセッションが必要", "{0}: 팔로우 거부됨 — 정상적이고 연결되어 있으며 잠기지 않은 세션 필요" };
            t["Flatten request: {0} / {1} — verify flat, retry manually if error"] = new[] { "平倉請求：{0} / {1} — 請確認已平倉，若出錯請手動重試", "全決済リクエスト: {0} / {1} — フラットを確認し、エラーの場合は手動で再試行", "청산 요청: {0} / {1} — 청산 여부를 확인하고 오류 시 수동으로 재시도" };
            t["Flatten acceptance uncertain — existing protection retained; duplicate reductions blocked until explicit provider reconciliation: {0}"] = new[] { "平倉是否被接受無法確定 — 保留現有保護；在明確完成供應端對帳前，封鎖重複減倉：{0}", "全決済が受理されたか不明 — 既存の保護を維持。プロバイダーとの明示的な照合が完了するまで、重複した数量削減はブロックされます: {0}", "청산 수락 여부 불확실 — 기존 보호 유지; 제공자와 명시적으로 대조할 때까지 중복 감축 차단: {0}" };
            t["FLATTEN FAILED {0}: {1}"] = new[] { "平倉失敗 {0}：{1}", "全決済に失敗 {0}: {1}", "청산 실패 {0}: {1}" };
            t["Flat requested for {0} follower account(s); other accounts keep copying."] = new[] { "已對 {0} 個跟單帳戶請求平倉；其他帳戶持續跟單。", "{0} 件のフォロワー口座に決済をリクエストしました。他の口座はコピーを継続します。", "팔로워 계좌 {0}개에 청산을 요청했습니다. 다른 계좌는 계속 복사합니다." };
            t["{0}: flatten abandonment refused — in-flight / unknown working orders remain"] = new[] { "{0}：拒絕放棄平倉 — 仍有處理中／未知的掛單", "{0}: 全決済の中止を拒否 — 処理中／不明な待機中の注文が残っています", "{0}: 청산 포기 거부됨 — 처리 중/알 수 없는 대기 주문이 남아 있음" };
            t["{0}: flatten abandonment refused — exposure evidence unresolved"] = new[] { "{0}：持倉證據尚未核實，無法放棄平倉請求。", "{0}：建玉が未確認のため決済要求を放棄できません。", "{0} 포지션이 확인되지 않아 청산 요청을 포기할 수 없습니다." };
            t["DURABLE LATCH WRITE FAILED: {0} / {1}. Entries paused; do not restart until reviewed."] = new[] { "持久鎖存寫入失敗：{0} / {1}。進場已暫停；審查完成前請勿重新啟動。", "永続ラッチの書き込みに失敗: {0} / {1}。エントリーを一時停止しました。確認が完了するまで再起動しないでください。", "영구 래치 쓰기 실패: {0} / {1}. 진입이 일시정지되었습니다. 검토 전에는 재시작하지 마십시오." };
            t["Settings index unreadable — Start blocked. {0}"] = new[] { "設定索引無法讀取 — 已封鎖開始。{0}", "設定インデックスを読み取れません — 開始をブロックしました。{0}", "설정 색인을 읽을 수 없음 — 시작이 차단되었습니다. {0}" };
            t["PERSISTENCE FAILURE — lock not durable; manual recovery required: {0}"] = new[] { "持久化失敗 — 鎖定未能持久保存；需人工處理：{0}", "永続化失敗 — ロックが永続化されていません；手動での復旧が必要：{0}", "영속화 실패 — 잠금이 영구 저장되지 않음; 수동 복구 필요: {0}" };
            t["Refresh error: {0}"] = new[] { "重新整理錯誤：{0}", "更新エラー：{0}", "새로고침 오류: {0}" };
            t["PERSISTENCE ERROR — entries paused, restart blocked until reviewed: {0}"] = new[] { "持久化錯誤 — 新進場已暫停，審查前禁止重新啟動：{0}", "永続化エラー — 新規エントリーは一時停止中、確認が完了するまで再起動をブロック：{0}", "영속화 오류 — 신규 진입 일시정지됨, 검토 전까지 재시작 차단: {0}" };
            t["UI action failed: {0}"] = new[] { "UI 操作失敗：{0}", "UI操作に失敗：{0}", "UI 작업 실패: {0}" };
            t["Invalid baseline telemetry: {0}"] = new[] { "基準數據無效：{0}", "基準値のデータが無効です。{0}", "기준값 데이터가 유효하지 않습니다. {0}" };
            t["{0}: Follow refused — account outside managed session; stop flat and select scope again."] = new[] { "{0}：已拒絕跟單 — 帳戶不在受管理的工作階段內；請在持倉歸零後停止，並重新選擇範圍。", "{0}：フォローを拒否 — 口座が管理対象セッション外です；フラットの状態で停止し、範囲を再選択してください。", "{0}: 팔로우 거부됨 — 계좌가 관리 세션 밖에 있음; 청산 후 중지하고 범위를 다시 선택하세요." };
            t["Applied editable risk snapshot to {0} account(s); per-account ratios / latch unchanged for bulk edits."] = new[] { "已將可編輯的風控快照套用至 {0} 個帳戶；批次編輯不會變更各帳戶的比例／鎖存。", "編集可能なリスクスナップショットを {0} 口座に適用；一括編集では口座ごとの比率／ラッチは変更されません。", "편집 가능한 리스크 스냅샷을 {0}개 계좌에 적용함; 일괄 편집 시 계좌별 비율/래치는 변경되지 않음." };
            t["Confirmed unlock: {0}; still disarmed."] = new[] { "已確認解除鎖定：{0}；仍為未啟動狀態。", "ロック解除を確認：{0}；引き続きディスアーム状態。", "잠금 해제 확인됨: {0}; 여전히 해제(disarmed) 상태." };
            t["Unlock refused: {0}"] = new[] { "已拒絕解除鎖定：{0}", "ロック解除を拒否：{0}", "잠금 해제 거부됨: {0}" };
            t["Instrument \"{0}\" not recognised. Examples: MNQ, ES 12-26, NQZ6."] = new[] { "無法辨識商品「{0}」。範例：MNQ、ES 12-26、NQZ6。", "銘柄「{0}」を認識できません。例：MNQ、ES 12-26、NQZ6。", "종목 \"{0}\"을(를) 인식할 수 없음. 예: MNQ, ES 12-26, NQZ6." };
            t["Instrument {0} is not available in this NinjaTrader (check the contract month / Instrument Manager)."] = new[] { "此 NinjaTrader 中無法使用商品 {0}（請檢查合約月份／Instrument Manager）。", "この NinjaTrader では銘柄 {0} を利用できません（限月／Instrument Manager を確認）。", "이 NinjaTrader에서는 종목 {0}을(를) 사용할 수 없음 (계약월/Instrument Manager 확인)." };
            t["Account list updated: {0}"] = new[] { "帳戶清單已更新：{0}", "口座リストを更新：{0}", "계좌 목록 업데이트됨: {0}" };
            t["Account list changed ({0}) — not applied while copying. Stop when flat, then the list refreshes."] = new[] { "帳戶清單已變更（{0}）— 跟單期間不會套用。請在持倉歸零後停止，清單才會重新整理。", "口座リストが変更されました（{0}）— コピー中は適用されません。フラット後に停止すると、リストが更新されます。", "계좌 목록이 변경됨 ({0}) — 복사 중에는 적용되지 않음. 청산 후 중지하면 목록이 새로고침됩니다." };
            t["Account sync error: {0}"] = new[] { "帳戶同步錯誤：{0}", "口座同期エラー：{0}", "계좌 동기화 오류: {0}" };
            t["Trading-day boundary {0} {1}:00 (DST aware). New entries paused. Baseline / latch NOT auto-reset. Confirm new baseline and unlock while flat."] = new[] { "交易日界線 {0} {1}:00（已考慮日光節約時間）。新進場已暫停。基準值／鎖存不會自動重設。請在持倉歸零時確認新基準值並解除鎖定。", "取引日境界 {0} {1}:00（夏時間考慮）。新規エントリーは一時停止中。ベースライン／ラッチは自動リセットされません。フラットの状態で新しいベースラインを確認し、ロックを解除してください。", "거래일 경계 {0} {1}:00 (서머타임 반영). 신규 진입 일시정지됨. 기준값/래치는 자동 초기화되지 않음. 청산 상태에서 새 기준값을 확인하고 잠금을 해제하세요." };
            t["Restore failed — Start blocked: {0}"] = new[] { "還原失敗 — 已封鎖開始：{0}", "復元に失敗 — 開始をブロックしました：{0}", "복원 실패 — 시작이 차단되었습니다: {0}" };
            t["Bulk {0} applied to highlighted followers; follow ticks unchanged."] = new[] { "已將批次{0}套用至選取的跟單帳戶；跟單勾選不變。", "一括{0}を選択中のフォロワーに適用；フォローのチェックは変更なし。", "일괄 {0}을(를) 선택한 팔로워에 적용함; 팔로우 체크는 변경되지 않음." };
            t["Bulk {0} refused: {1}"] = new[] { "批次{0}已被拒絕：{1}", "一括{0}を拒否：{1}", "일괄 {0} 거부됨: {1}" };
            t["From Leader refused: {0}"] = new[] { "取自主帳戶已被拒絕：{0}", "リーダーからの取得を拒否：{0}", "리더에서 가져오기 거부됨: {0}" };
            t["{0} open order(s) [{1}]"] = new[] { "{0} 筆未平倉委託單 [{1}]", "未約定注文 {0} 件 [{1}]", "미체결 주문 {0}건 [{1}]" };
            t["Blocked by {0}."] = new[] { "已被 {0} 封鎖。", "{0} によりブロックされました。", "{0}에 의해 차단됨." };
            t["Selected instrument already has a position / working order. No adoption or catch-up. {0}"] = new[] { "所選商品已有持倉／掛單。不採納、不補單。{0}", "選択した銘柄には既にポジション／待機中の注文があります。引き継ぎ・キャッチアップは行いません。{0}", "선택한 종목에 이미 포지션/대기 주문이 있음. 인수 및 따라잡기 없음. {0}" };
            t["{0} lot UNPROTECTED (no protective exit working) — check NinjaTrader now and place or flatten by hand; this copier will not create it"] = new[] { "{0} 口未受保護（無保護出場單掛出）— 請立即檢查 NinjaTrader，並手動下單或平倉；本跟單程式不會建立保護單", "{0} ロットが保護なし（保護決済注文が待機していません）— 今すぐ NinjaTrader を確認し、手動で注文するか決済してください；このコピーツールは注文を作成しません", "{0}랏 보호 없음 (대기 중인 보호 청산 주문 없음) — 지금 NinjaTrader를 확인하고 수동으로 주문하거나 청산하세요; 이 복사기는 주문을 생성하지 않습니다" };
            t["{0} lots UNPROTECTED (no protective exit working) — check NinjaTrader now and place or flatten by hand; this copier will not create it"] = new[] { "{0} 口未受保護（無保護出場單掛出）— 請立即檢查 NinjaTrader，並手動下單或平倉；本跟單程式不會建立保護單", "{0} ロットが保護なし（保護決済注文が待機していません）— 今すぐ NinjaTrader を確認し、手動で注文するか決済してください；このコピーツールは注文を作成しません", "{0}랏 보호 없음 (대기 중인 보호 청산 주문 없음) — 지금 NinjaTrader를 확인하고 수동으로 주문하거나 청산하세요; 이 복사기는 주문을 생성하지 않습니다" };
            t["CashValue · {0} · {1}\nNetLiquidation (net equity, NOT cash balance): {2} {3}\nAccount.Get reports provider values; currency argument does not convert. Dash = unavailable/disconnected. Synthetic rows are not broker data."] = new[] { "CashValue · {0} · {1}\nNetLiquidation（淨值，非現金餘額）：{2} {3}\nAccount.Get 回報的是供應端的數值；幣別參數不會進行換算。破折號 = 無法取得／已斷線。合成列並非券商資料。", "CashValue · {0} · {1}\nNetLiquidation（純資産、現金残高ではありません）：{2} {3}\nAccount.Get はプロバイダーの値を返します；通貨引数では換算されません。ダッシュ = 取得不可／切断。合成行はブローカーのデータではありません。", "CashValue · {0} · {1}\nNetLiquidation (순자산, 현금 잔고 아님): {2} {3}\nAccount.Get은 제공자 값을 보고함; 통화 인수는 환산하지 않음. 대시 = 사용 불가/연결 끊김. 합성 행은 브로커 데이터가 아님." };
            t["→  {0} followers  "] = new[] { "→  {0} 個跟單帳戶  ", "→  フォロワー {0}  ", "→  팔로워 {0}명  " };
            t["{0} TICKED  /  {1} ACCTS     ·     P/L  {2}"] = new[] { "已勾選 {0}  /  帳戶 {1}     ·     P/L  {2}", "チェック {0}  /  口座 {1}     ·     P/L  {2}", "체크 {0}  /  계좌 {1}     ·     P/L  {2}" };
            t["{0} sel / {1} rows"] = new[] { "已選 {0} / 共 {1} 列", "選択 {0} / {1} 行", "선택 {0} / {1}행" };
            t["● {0} LOCKED · check NinjaTrader, then review each reason"] = new[] { "● {0} 已鎖定 · 請檢查 NinjaTrader，再逐一審查原因", "● {0} ロック中 · NinjaTrader を確認し、各理由を確認してください", "● {0} 잠김 · NinjaTrader를 확인한 후 각 사유를 검토하세요" };
            t["⚠ {0} account(s) with a settings note · hover State"] = new[] { "⚠ {0} 個帳戶有設定備註 · 請將游標移至狀態欄", "⚠ 設定メモのある口座 {0} 件 · 状態にカーソルを合わせてください", "⚠ 설정 메모가 있는 계좌 {0}개 · 상태에 마우스를 올리세요" };
            t["Ratio gives 0 lots for a {0}-lot leader order"] = new[] { "對於 {0} 口的主帳戶委託單，比例換算結果為 0 口", "リーダーの {0} ロット注文に対し、比率では 0 ロットになります", "리더의 {0}랏 주문에 대해 비율 적용 결과가 0랏임" };
            t["over Max {0}: that order is skipped, not reduced"] = new[] { "超過上限 {0}：該筆會整筆略過，不會減量", "最大 {0} を超えるため、その注文は丸ごと見送られます（減らしません）", "최대 {0} 초과: 그 주문은 줄이지 않고 통째로 건너뜁니다" };
            t["Over advisory limit: {0}%"] = new[] { "超出建議上限：{0}%", "推奨上限を超過：{0}%", "권고 한도 초과: {0}%" };
            t["Within advisory limit: {0}%"] = new[] { "在建議上限內：{0}%", "推奨上限内：{0}%", "권고 한도 이내: {0}%" };
            t["Account {0} remains LOCKED: {1}.\nRequest unlock? This does NOT arm copying; current risk conditions will be rechecked, baseline unchanged."] = new[] { "帳戶 {0} 仍為已鎖定：{1}。\n要申請解除鎖定嗎？這不會啟動跟單；將重新檢查目前的風控條件，基準值不變。", "口座 {0} は引き続きロック中：{1}。\nロック解除を要求しますか？コピーは開始されません；現在のリスク条件を再確認し、ベースラインは変更されません。", "계좌 {0}은(는) 여전히 잠김: {1}.\n잠금 해제를 요청할까요? 복사는 시작되지 않음; 현재 리스크 조건을 다시 확인하며 기준값은 변경되지 않음." };
            t["{0}{1}FLATTEN exactly {2} account(s), only {3}.\n{4}\nNew copies will be blocked BEFORE flatten requests. This cancels working orders and closes positions on that instrument. Retry/error remains visible."] = new[] { "{0}{1}對恰好 {2} 個帳戶平倉，僅限 {3}。\n{4}\n在送出平倉請求之前，將先封鎖新的跟單。此操作會取消掛單並平掉該商品的持倉。重試／錯誤仍會顯示。", "{0}{1}正確に {2} 口座を全決済、対象は {3} のみ。\n{4}\n全決済リクエストの前に新規コピーをブロックします。この操作は待機中の注文をキャンセルし、その銘柄のポジションを決済します。再試行／エラーは引き続き表示されます。", "{0}{1}정확히 {2}개 계좌를 청산, {3}만 대상.\n{4}\n청산 요청 전에 새 복사가 차단됩니다. 이 작업은 대기 주문을 취소하고 해당 종목의 포지션을 청산합니다. 재시도/오류는 계속 표시됩니다." };
            t["*** DRY RUN: nothing will be sent; decisions are only logged. ***"] = new[] { "*** DRY RUN（試運行）：不會送出任何內容；決策僅記錄於日誌。***", "*** DRY RUN（ドライラン）：何も送信されません；判断はログに記録されるのみ。***", "*** DRY RUN (드라이런): 아무것도 전송되지 않음; 결정은 로그에만 기록됨. ***" };
            t["FLAT ONE ACCOUNT. "] = new[] { "單一帳戶平倉。 ", "単一口座を全決済。 ", "단일 계좌 청산. " };
            t["Risk settings — {0} account(s)"] = new[] { "風控設定 — {0} 個帳戶", "リスク設定 — {0} 口座", "리스크 설정 — 계좌 {0}개" };
            t["Apply to {0} account(s)"] = new[] { "套用至 {0} 個帳戶", "{0} 口座に適用", "계좌 {0}개에 적용" };
            t["Leader: {0}   Instrument: {1}"] = new[] { "主帳戶：{0}   商品：{1}", "リーダー：{0}   銘柄：{1}", "리더: {0}   종목: {1}" };
            t["{0} follower:"] = new[] { "{0} 個跟單帳戶：", "フォロワー {0}：", "팔로워 {0}명:" };
            t["{0} followers:"] = new[] { "{0} 個跟單帳戶：", "フォロワー {0}：", "팔로워 {0}명:" };
            t["  {0}  ratio invalid — will NOT copy"] = new[] { "  {0}  比例無效 — 將不會跟單", "  {0}  比率が無効 — コピーされません", "  {0}  비율 잘못됨 — 복사되지 않음" };
            t["  {0}  ratio {1}  → {2} lot when the leader trades {3}"] = new[] { "  {0}  比例 {1}  → 當主帳戶交易 {3} 時為 {2} 口", "  {0}  比率 {1}  → リーダーが {3} を取引すると {2} ロット", "  {0}  비율 {1}  → 리더가 {3}을(를) 거래하면 {2}랏" };
            t["  {0}  ratio {1}  → {2} lots when the leader trades {3}"] = new[] { "  {0}  比例 {1}  → 當主帳戶交易 {3} 時為 {2} 口", "  {0}  比率 {1}  → リーダーが {3} を取引すると {2} ロット", "  {0}  비율 {1}  → 리더가 {3}을(를) 거래하면 {2}랏" };
            t["(none)"] = new[] { "（無）", "（なし）", "(없음)" };
            t["Source PT {0}; DD {1} ({2}); DLL {3}; mini cap {4}; consistency {5}"] = new[] { "來源 PT {0}；DD {1}（{2}）；DLL {3}；迷你合約上限 {4}；一致性 {5}", "ソース PT {0}；DD {1}（{2}）；DLL {3}；ミニ上限 {4}；一貫性 {5}", "출처 PT {0}; DD {1} ({2}); DLL {3}; 미니 한도 {4}; 일관성 {5}" };
            t["Source: propfirmsdrama.com/full-comparison/ — 2026-10-02; TPT 2026-08-31. Verify current firm rules. Funded/eval stages differ; scaling may lower cap."] = new[] { "來源：propfirmsdrama.com/full-comparison/ — 2026-10-02；TPT 2026-08-31。請核實最新的公司規則。資金帳戶與評估階段不同；規模擴增可能降低上限。", "出典：propfirmsdrama.com/full-comparison/ — 2026-10-02；TPT 2026-08-31。最新の会社ルールを確認してください。ファンデッド／評価の段階で異なります；スケーリングで上限が下がる場合があります。", "출처: propfirmsdrama.com/full-comparison/ — 2026-10-02; TPT 2026-08-31. 최신 업체 규정을 확인하세요. 펀디드/평가 단계에 따라 다르며; 스케일링으로 한도가 낮아질 수 있음." };
            t["DD amount is NOT an absolute equity floor. Confirm your floor manually. Optional/soft DLL stays off unless chosen. Consistency is advisory, needs supplied history."] = new[] { "DD 金額並非絕對的淨值底線。請自行手動確認您的底線。選用／軟性 DLL 除非選擇，否則維持關閉。一致性僅供參考，且需提供歷史資料。", "DD 金額は絶対的なエクイティの下限ではありません。下限は手動で確認してください。オプション／ソフト DLL は選択しない限りオフのままです。一貫性は参考情報で、履歴データの提供が必要です。", "DD 금액은 절대적인 자산 하한이 아님. 하한은 직접 확인하세요. 선택/소프트 DLL은 선택하지 않으면 꺼진 상태로 유지됨. 일관성은 참고용이며 제공된 이력이 필요함." };
            t["Disarmed"] = new[] { "未啟動", "アーム解除", "해제됨" };
            t["Disconnected"] = new[] { "已斷線", "切断", "연결 끊김" };
            t["Copy"] = new[] { "跟單", "コピー", "복사" };
            t["Risk"] = new[] { "風控", "リスク", "위험" };
            t["Logs"] = new[] { "日誌", "ログ", "로그" };
            t["Language"] = new[] { "語言", "言語", "언어" };
            t["Settings"] = new[] { "設定", "設定", "설정" };
            t["Language changed to {0}."] = new[] { "語言已切換為 {0}。", "言語を {0} に変更しました。", "언어가 {0}(으)로 변경되었습니다." };
            t["Language can only be changed while stopped (not attached to a session)."] = new[] { "僅能在未連接任何跟單工作階段（已停止）時切換語言。", "言語の変更は停止中（セッション未接続）のみ可能です。", "언어는 중지 상태(세션에 연결되지 않음)에서만 변경할 수 있습니다." };
            t["Interface language"] = new[] { "介面語言", "表示言語", "인터페이스 언어" };
            t["(would NOT copy)"] = new[] { "（不會跟單）", "（コピーされません）", "(복사되지 않음)" };
            t["  /  Trade Copier"] = new[] { "  /  交易複製器", "  /  トレードコピー", "  /  트레이드 복사기" };
            t["Alias"] = new[] { "別名", "別名", "별칭" };
            t["Ratio"] = new[] { "比例", "比率", "비율" };
            t["Conn"] = new[] { "連線", "接続", "연결" };
            t["Group"] = new[] { "群組", "グループ", "그룹" };
            t["{0}: leader exit refused — no independent exit capacity; existing protection retained. Use an explicit shared OCO for alternatives."] = new[] { "{0}：已拒絕主帳戶出場單 — 沒有獨立的出場容量；保留現有保護。如需替代出場單，請使用明確共用的 OCO。", "{0}: リーダーの決済を拒否 — 独立した決済の余力がありません。既存の保護は維持されます。代替が必要な場合は、明示的に共有した OCO を使用してください。", "{0}: 리더 청산 거부됨 — 독립적인 청산 수량 여유가 없음; 기존 보호 주문은 유지됨. 대안이 필요하면 명시적으로 공유한 OCO를 사용하세요." };
            t["Certified OCO cancellation unresolved: {0}"] = new[] { "已認證的 OCO 取消尚未解決：{0}", "認証済みの OCO キャンセルが未解決: {0}", "인증된 OCO 취소가 해결되지 않음: {0}" };
            t["Late execution after provider-confirmed Flat — captured evidence retained; manual reconciliation required"] = new[] { "供應端確認平倉後出現延遲成交 — 已保留擷取的證據；需人工對帳", "プロバイダーが全決済を確認した後に遅延約定 — 取得した証拠は保持；手動での照合が必要", "제공자가 청산을 확인한 뒤 늦은 체결 발생 — 수집된 증거 보존; 수동 대사 필요" };
            t["OCO group fill exceeds captured allocated entry lots — reversal / double fill evidence retained; manual recovery required"] = new[] { "OCO 群組成交量超過已擷取的分配進場口數 — 已保留反向／重複成交證據；需人工處理", "OCO グループの約定数量が取得済みの割当エントリー数量を超過 — 反転／二重約定の証拠は保持；手動での復旧が必要", "OCO 그룹 체결 수량이 수집된 배분 진입 수량을 초과함 — 반전/이중 체결 증거 보존; 수동 복구 필요" };
            t["Protective group terminal with uncovered allocated exposure — manual recovery required"] = new[] { "保護群組已終結，但分配的部位仍未受保護 — 需人工處理", "保護グループが終了したが、割り当てた建玉が未保護 — 手動での復旧が必要", "보호 그룹이 종료되었으나 배분된 포지션이 보호되지 않음 — 수동 복구 필요" };
            t["group support frontier changed before cancel authorization; cancellation NOT sent"] = new[] { "取消授權前群組支援邊界已變更；取消單未送出", "キャンセル承認の前にグループのサポート境界が変更されました。キャンセルは送信されていません", "취소 승인 전에 그룹 지원 경계가 변경됨; 취소는 전송되지 않음" };
            t["waiting protection frontier changed before submit authorization; submission NOT sent"] = new[] { "送出授權前等待中的保護邊界已變更；委託單未送出", "送信承認の前に待機中の保護境界が変更されました。送信されていません", "제출 승인 전에 대기 중인 보호 경계가 변경됨; 제출되지 않음" };
            t["Ask before:"] = new[] { "操作前確認：", "実行前に確認：", "실행 전 확인:" };
            t["Start"] = new[] { "開始", "開始", "시작" };
            t["Flat (row)"] = new[] { "單一帳戶平倉", "行の決済", "행 청산" };
            t["Flatten selected / all"] = new[] { "選取／全部平倉", "選択／全決済", "선택/전체 청산" };
            t["Confirm before Start (follower list and ratios)"] = new[] { "開始前確認（跟單帳戶清單及比例）", "開始前に確認（フォロワー一覧と比率）", "시작 전 확인(팔로워 목록 및 비율)" };
            t["Confirm before a row's Flat button closes that one account"] = new[] { "單行平倉按鈕平掉該帳戶前確認", "行の決済ボタンでその口座を決済する前に確認", "행의 청산 버튼으로 해당 계좌를 청산하기 전에 확인" };
            t["Limit flat on"] = new[] { "達限平倉：開", "上限で決済：オン", "한도 청산: 켜기" };
            t["Limit flat off"] = new[] { "達限平倉：關", "上限で決済：オフ", "한도 청산: 끄기" };
            t["When Tgt or DLL is hit: flatten that account once (never retried) for highlighted accounts"] = new[] { "選取的帳戶達到每日目標或每日虧損上限時：平倉該帳戶一次（不會重試）", "選択口座が日次目標または日次損失上限に達したとき：その口座を1回だけ決済（再試行なし）", "선택한 계좌가 일일 목표 또는 일일 손실 한도에 도달하면: 해당 계좌를 한 번 청산(재시도 없음)" };
            t["When Tgt or DLL is hit: only lock and stop copying (default) for highlighted accounts"] = new[] { "選取的帳戶達到每日目標或每日虧損上限時：只鎖定並停止跟單（預設）", "選択口座が日次目標または日次損失上限に達したとき：ロックしてコピーを停止するのみ（既定）", "선택한 계좌가 일일 목표 또는 일일 손실 한도에 도달하면: 잠그고 복사만 중지(기본값)" };
            t["Flat at limit: when this account hits its Tgt or DLL, flatten it ONCE (never retried). Off = only lock and stop copying."] = new[] { "達限平倉：此帳戶達到每日目標或每日虧損上限時平倉一次（不會重試）。關閉＝只鎖定並停止跟單。", "上限で決済：この口座が日次目標または日次損失上限に達したら1回だけ決済（再試行なし）。オフ＝ロックしてコピー停止のみ。", "한도 청산: 이 계좌가 일일 목표 또는 일일 손실 한도에 도달하면 한 번 청산(재시도 없음). 끄기 = 잠그고 복사만 중지." };
            t["Flat@Lim"] = new[] { "達限平倉", "上限決済", "한도청산" };
            t["Confirmation skipped (turned off on the Settings tab): {0}"] = new[] { "已略過確認（已在設定分頁關閉）：{0}", "確認を省略（設定タブでオフ）：{0}", "확인 생략(설정 탭에서 끔): {0}" };
            t["Confirmation turned back on: {0}"] = new[] { "已重新開啟確認：{0}", "確認を再びオン：{0}", "확인 다시 켬: {0}" };
            t["Settings NOT saved: {0}"] = new[] { "未能儲存設定：{0}", "設定を保存できませんでした。{0}", "설정을 저장하지 못했습니다. {0}" };
            t["Dry run is ON: nothing will be sent."] = new[] { "試運行已開啟：不會傳送任何指令。", "ドライランはオン：何も送信されません。", "드라이런 켜짐: 아무것도 전송되지 않습니다." };
            t["{0}: dry run: no position was ever opened"] = new[] { "{0}：試運行：從未開倉", "{0}: ドライラン: ポジションは一度も建てられていません", "{0}: 드라이런: 포지션이 열린 적이 없습니다" };
            t["{0}: Flatten already in progress — not sent again; wait for confirmation or check NinjaTrader"] = new[] { "{0}：平倉已在進行中 — 不會重複傳送；請等待確認或查看 NinjaTrader", "{0}: 決済は処理中 — 再送信しません。確認を待つか NinjaTrader を確認してください", "{0}: 청산 진행 중 — 다시 보내지 않음; 확인을 기다리거나 NinjaTrader를 확인하십시오" };
            t["Exit order still working on a FLAT account — if it fills it opens a NEW position; cancel it in NinjaTrader"] = new[] { "已平倉帳戶仍有出場單在運作 — 一旦成交將開出新倉；請在 NinjaTrader 取消該委託", "決済済み口座で決済注文がまだ有効 — 約定すると新規ポジションになります。NinjaTrader で取消してください", "포지션이 없는 계좌에 청산 주문이 아직 작동 중 — 체결되면 새 포지션이 열립니다; NinjaTrader에서 취소하십시오" };
            t["To Tgt"] = new[] { "距目標", "目標まで", "목표까지" };
            t["Loss left"] = new[] { "可虧餘額", "損失余力", "손실 여유" };
            t["Amount remaining to daily target (read-only, computed from P/L)"] = new[] { "距每日目標尚餘金額（唯讀，由損益計算）", "日次目標までの残り金額（読み取り専用、損益から計算）", "일일 목표까지 남은 금액 (읽기 전용, 손익으로 계산)" };
            t["How much more can be lost before the daily loss limit (read-only, computed from P/L)"] = new[] { "觸及每日虧損上限前尚可虧損的金額（唯讀，由損益計算）", "日次損失上限に達するまでに失える残り金額（読み取り専用、損益から計算）", "일일 손실 한도까지 더 잃을 수 있는 금액 (읽기 전용, 손익으로 계산)" };
            t["Columns"] = new[] { "欄位", "列", "열" };
            t["Show all columns"] = new[] { "顯示全部欄位", "すべての列を表示", "모든 열 표시" };
            t["Show or hide columns (also: right-click a column header). Saved for next time."] = new[] { "顯示或隱藏欄位（亦可在欄位標題按右鍵）。設定會保存。", "列の表示／非表示（列見出しの右クリックでも可）。次回も保持されます。", "열 표시/숨기기 (열 머리글 우클릭으로도 가능). 다음에도 유지됩니다." };
            t["Follow tick, state, Off / Flat, Qty and connection are always shown"] = new[] { "跟單勾選、狀態、OFF／平倉、數量及連線一律顯示", "フォローのチェック、状態、Off／決済、数量、接続は常に表示", "팔로우 체크, 상태, Off/청산, 수량, 연결은 항상 표시" };
            t["Unlock all"] = new[] { "全部解鎖", "すべてロック解除", "모두 잠금 해제" };
            t["Unlock every locked follower that is flat, connected and no longer at a risk limit (one confirmation). The others stay locked with their reason in Logs. Does NOT start copying."] = new[] { "解鎖所有已平倉、已連線且未再觸及風控限額的已鎖定跟單帳戶（只需確認一次）。其餘帳戶保持鎖定，原因列於日誌。不會開始跟單。", "フラットで接続済み、かつリスク上限に達していない、ロック中のすべてのフォロワーを解除します（確認は 1 回）。その他はロックのままで、理由はログに表示されます。コピーは開始しません。", "청산 상태이고 연결되어 있으며 더 이상 리스크 한도에 도달하지 않은 잠긴 팔로워를 모두 해제합니다(확인 1회). 나머지는 잠긴 상태로 남고 이유는 로그에 표시됩니다. 복사를 시작하지 않습니다." };
            t["Unlock all: no locked account."] = new[] { "全部解鎖：沒有已鎖定的帳戶。", "すべてロック解除：ロック中の口座はありません。", "모두 잠금 해제: 잠긴 계좌가 없습니다." };
            t["Unlock all: nothing can be unlocked yet. Still locked: {0}"] = new[] { "全部解鎖：目前沒有可解鎖的帳戶。仍鎖定：{0}", "すべてロック解除：まだ解除できる口座はありません。ロック継続：{0}", "모두 잠금 해제: 아직 해제할 수 있는 계좌가 없습니다. 계속 잠김: {0}" };
            t["Unlock {0} account(s)? Each one is flat, connected and no longer at a risk limit:\n{1}\nThis does NOT start copying; tick them again and press Start."] = new[] { "解鎖 {0} 個帳戶？每個帳戶均已平倉、已連線，且未再觸及風控限額：\n{1}\n此操作不會開始跟單；請重新勾選並按「開始」。", "{0} 口座のロックを解除しますか？いずれもフラット、接続済みで、リスク上限に達していません：\n{1}\nコピーは開始しません。再度チェックして Start を押してください。", "{0}개 계좌의 잠금을 해제할까요? 모두 청산 상태이고 연결되어 있으며 리스크 한도에 도달하지 않았습니다:\n{1}\n복사를 시작하지 않습니다. 다시 체크하고 Start를 누르십시오." };
            t["Stay locked ({0}):\n{1}"] = new[] { "保持鎖定（{0}）：\n{1}", "ロック継続（{0}）：\n{1}", "잠금 유지 ({0}):\n{1}" };
            t["Unlock all cancelled; nothing changed."] = new[] { "已取消全部解鎖；沒有任何變更。", "すべてロック解除を取り消しました。変更はありません。", "모두 잠금 해제를 취소했습니다. 변경 사항 없음." };
            t["Still locked: {0}"] = new[] { "仍鎖定：{0}", "ロック継続：{0}", "계속 잠김: {0}" };
            t["Position or working order on the instrument"] = new[] { "該商品仍有持倉或掛單", "銘柄にポジションまたは未約定注文あり", "종목에 포지션 또는 미체결 주문 있음" };
            t["Daily target still reached"] = new[] { "仍達每日目標", "日次目標にまだ到達中", "일일 목표에 아직 도달 상태" };
            t["Daily loss still reached"] = new[] { "仍達每日虧損上限", "日次損失上限にまだ到達中", "일일 손실 한도에 아직 도달 상태" };
            t["Drawdown floor still reached"] = new[] { "仍達回撤下限", "ドローダウン下限にまだ到達中", "드로다운 하한에 아직 도달 상태" };
            t["Issues"] = new[] { "問題", "問題", "문제" };
            t["No locks or notes."] = new[] { "沒有鎖定或設定提示。", "ロックや設定の注意はありません。", "잠금이나 설정 알림이 없습니다." };
            t["Open the Issues tab"] = new[] { "開啟「問題」分頁", "「問題」タブを開く", "'문제' 탭 열기" };
            t["Same side/qty does not mean same fill price. Badge only — no auto trade."] = new[] { "相同方向／數量不代表相同成交價。僅為標示 — 不會自動交易。", "同じ方向／数量でも、同じ約定価格とは限りません。表示のみ — 自動売買はありません。", "같은 방향/수량이라고 같은 체결가는 아닙니다. 표시 전용 — 자동 매매 없음." };
            t["Waiting for position reports"] = new[] { "等待持倉回報", "建玉レポートを待っています", "포지션 보고를 기다리는 중" };
            t["Quantity matches"] = new[] { "數量一致", "数量は一致", "수량 일치" };
            t["Quantity diverges"] = new[] { "數量偏離", "数量が乖離", "수량 불일치" };
            t["Average fill diverges"] = new[] { "成交均價偏差", "平均約定価格が乖離", "평균 체결가 불일치" };
            t["Unavailable: not comparable"] = new[] { "不可用：無法比較", "利用不可：比較できません", "사용 불가: 비교할 수 없음" };
            t["Unavailable: platform contract missing"] = new[] { "不可用：平台未提供均價或 tick 契約", "利用不可：プラットフォームに平均価格またはティック契約がありません", "사용 불가: 플랫폼에 평균가 또는 틱 계약이 없음" };
            t["Unavailable: disconnected"] = new[] { "不可用：已斷線", "利用不可：切断されています", "사용 불가: 연결 끊김" };
            t["Unavailable: instrument mismatch"] = new[] { "不可用：合約不符", "利用不可：銘柄が一致しません", "사용 불가: 종목 불일치" };
            t["Unavailable: stale report"] = new[] { "不可用：回報已過期", "利用不可：レポートの期限が切れています", "사용 불가: 보고가 만료됨" };
            t["Unavailable: leader flat"] = new[] { "不可用：主帳戶無持倉", "利用不可：リーダーに建玉がありません", "사용 불가: 리더 포지션 없음" };
            t["Unavailable: average price missing"] = new[] { "不可用：缺少均價", "利用不可：平均価格がありません", "사용 불가: 평균가 없음" };
            t["Unavailable: tick size invalid"] = new[] { "不可用：tick 大小無效", "利用不可：ティックサイズが無効です", "사용 불가: 틱 크기가 잘못됨" };
            t["Unavailable: scale settings invalid"] = new[] { "不可用：比例設定無效", "利用不可：比率設定が無効です", "사용 불가: 비율 설정이 잘못됨" };
            t["Leader row is the comparison baseline"] = new[] { "主帳戶列是比較基準", "リーダー行は比較の基準です", "리더 행은 비교 기준입니다" };
            t["Expected quantity {0} · actual delta {1}"] = new[] { "預期數量 {0} · 實際差額 {1}", "想定数量 {0} · 実際の差 {1}", "예상 수량 {0} · 실제 차이 {1}" };
            t["Average-price delta {0} ticks · adverse {1} ticks"] = new[] { "均價差 {0} ticks · 不利滑價 {1} ticks", "平均価格差 {0} ティック · 不利な滑り {1} ティック", "평균가 차이 {0}틱 · 불리한 슬리피지 {1}틱" };
            t["Avg drift {0}: {1} (display only — no order)"] = new[] { "均價偏差 {0}：{1}（僅顯示 — 不會下單）", "平均価格の乖離 {0}: {1}（表示のみ — 注文しません）", "평균가 괴리 {0}: {1} (표시 전용 — 주문 없음)" };
            t["Warn if avg differs by more than"] = new[] { "若均價相差超過", "平均価格の差が次を超えたら警告", "평균가 차이가 다음을 넘으면 경고" };
            t["ticks (display only)"] = new[] { "個 ticks（僅顯示）", "ティック（表示のみ）", "틱 (표시 전용)" };
            t["Warn if avg differs by more than N ticks (display only)"] = new[] { "若均價相差超過 N 個 ticks 則警告（僅顯示）", "平均価格が N ティックを超えて異なる場合に警告（表示のみ）", "평균가가 N틱을 넘어 다르면 경고 (표시 전용)" };
            t["Display preference ignored; avg warn ticks reset to the default. Badge only — no order."] = new[] { "顯示偏好已忽略；均價警告 ticks 已回復預設。僅為標示 — 不會下單。", "表示設定を無視しました。平均価格の警告ティックは既定に戻しました。表示のみ — 注文しません。", "표시 설정을 무시했습니다. 평균가 경고 틱을 기본값으로 되돌렸습니다. 표시 전용 — 주문 없음." };
            t["Avg warn ticks must be a whole number from 0 to 100 (display only)"] = new[] { "均價警告 ticks 必須是 0 到 100 的整數（僅顯示）", "平均価格の警告ティックは 0 から 100 の整数にしてください（表示のみ）", "평균가 경고 틱은 0에서 100 사이의 정수여야 합니다 (표시 전용)" };
            t["Position consistency display failed: {0}"] = new[] { "持倉一致性顯示失敗：{0}", "建玉の整合表示に失敗しました：{0}", "포지션 정합 표시 실패: {0}" };
            t["Drift"] = new[] { "偏差", "乖離", "괴리" };
            t["wait"] = new[] { "等待", "待機", "대기" };
            t["n/a"] = new[] { "不適用", "該当なし", "해당 없음" };
            t["Avg warn ticks NOT saved (used for this session only): {0}"] = new[] { "均價警告 ticks 未儲存（僅本次工作階段使用）：{0}", "平均価格の警告ティックは保存されていません（このセッションのみ使用）：{0}", "평균가 경고 틱이 저장되지 않음 (이번 세션에만 사용): {0}" };
            t["access denied"] = new[] { "拒絕存取", "アクセスが拒否されました", "액세스가 거부되었습니다" };
            t["I/O error"] = new[] { "I/O 錯誤", "I/O エラー", "I/O 오류" };
            t["Armed explicitly: {0} follower(s)."] = new[] { "已手動啟動 {0} 個跟單帳戶。", "フォロワー {0} 口座を手動で開始しました。", "팔로워 계좌 {0}개를 수동으로 시작했습니다." };
            t["Confirmation turned off: {0} (Unlock still requires confirmation)"] = new[] { "已關閉確認：{0}（解鎖仍需確認）", "確認をオフにしました：{0}（ロック解除には確認が必要です）", "확인 해제: {0} (잠금 해제 시 확인 필요)" };
            t["Micro Nasdaq-100"] = new[] { "微型納斯達克100", "マイクロ Nasdaq-100", "마이크로 나스닥100" };
            t["Nasdaq-100"] = new[] { "納斯達克100", "Nasdaq-100", "나스닥100" };
            t["Micro S&P 500"] = new[] { "微型標普500", "マイクロ S&P 500", "마이크로 S&P 500" };
            t["S&P 500"] = new[] { "標普500", "S&P 500", "S&P 500" };
            t["Micro Dow"] = new[] { "微型道瓊", "マイクロダウ", "마이크로 다우" };
            t["Dow"] = new[] { "道瓊", "ダウ", "다우" };
            t["Micro Russell 2000"] = new[] { "微型羅素2000", "マイクロ Russell 2000", "마이크로 러셀 2000" };
            t["Russell 2000"] = new[] { "羅素2000", "Russell 2000", "러셀 2000" };
            t["Micro Gold"] = new[] { "微型黃金", "マイクロゴールド", "마이크로 골드" };
            t["Gold"] = new[] { "黃金", "ゴールド", "골드" };
            t["Micro Silver"] = new[] { "微型白銀", "マイクロシルバー", "마이크로 실버" };
            t["Silver"] = new[] { "白銀", "シルバー", "실버" };
            t["Micro Crude Oil"] = new[] { "微型原油", "マイクロ原油", "마이크로 원유" };
            t["Crude Oil"] = new[] { "原油", "原油", "원유" };
            t["Equity index"] = new[] { "股指", "株価指数", "주가지수" };
            t["Metals"] = new[] { "金屬", "金属", "금속" };
            t["Energy"] = new[] { "能源", "エネルギー", "에너지" };
            t["Recent"] = new[] { "最近使用", "最近", "최근" };
            t["choose month"] = new[] { "選擇月份", "月を選択", "월 선택" };
            t["Stopped"] = new[] { "已停止", "停止中", "중지됨" };
            t["Pause new entries"] = new[] { "暫停新進場", "新規エントリーを一時停止", "신규 진입 일시정지" };
            t["Front contract is now {0}"] = new[] { "目前近月合約是 {0}", "現在の限月は {0} です", "현재 근월물은 {0}" };
            t["Use {0}"] = new[] { "使用 {0}", "{0} を使用", "{0} 사용" };
            t["Contract roll date estimated for {0}; check NinjaTrader's Instrument Manager."] = new[] { "合約換月日期為 {0} 之估計值；請在 NinjaTrader 的 Instrument Manager 中確認。", "{0} の限月ロール日は推定値です。NinjaTrader の Instrument Manager で確認してください。", "{0}의 롤오버 날짜는 추정값입니다. NinjaTrader의 Instrument Manager에서 확인하세요." };
            t["NinjaTrader {0} is not the tested version ({1}). It may still work; report problems."] = new[] { "NinjaTrader {0} 不是已測試版本（{1}）。可能仍可運作；如有問題請回報。", "NinjaTrader {0} はテスト済みバージョン（{1}）ではありません。動作する可能性はありますが、問題があれば報告してください。", "NinjaTrader {0}은(는) 테스트된 버전({1})이 아닙니다. 작동할 수 있지만 문제가 있으면 보고해 주세요." };
            t["Dry run: on"] = new[] { "試運行：開", "ドライラン：オン", "드라이런: 켜짐" };
            t["Dry run: off"] = new[] { "試運行：關", "ドライラン：オフ", "드라이런: 꺼짐" };
            t["Instrument picker"] = new[] { "商品選擇器", "銘柄ピッカー", "종목 선택기" };
            t["Switch the instrument to the current front contract"] = new[] { "將商品切換至目前近月合約", "銘柄を現在の限月に切り替える", "종목을 현재 근월물로 전환" };
            t["Monitor"] = new[] { "監察", "モニター", "모니터" };
            t["Locked accounts"] = new[] { "已鎖定帳戶", "ロック中の口座", "잠긴 계좌" };
            t["Unprotected lots"] = new[] { "無保護手數", "保護されていないロット", "미보호 로트" };
            t["Today P/L"] = new[] { "今日盈虧", "本日の損益", "오늘 손익" };
            t["Group by firm"] = new[] { "依公司分組", "会社でグループ化", "회사별 그룹" };
            t["Flatten selected"] = new[] { "平倉所選", "選択項目を全決済", "선택 항목 청산" };
            t["Flatten all"] = new[] { "全部平倉", "すべて全決済", "모두 청산" };
            t["This session"] = new[] { "本次工作階段", "このセッション", "이번 세션" };
            t["Bulk edit (highlighted follower accounts · only while stopped)"] = new[] { "批次編輯（已選取的跟單帳戶 · 僅限停止時）", "一括編集（選択中のフォロワー口座 · 停止中のみ）", "일괄 편집 (선택한 팔로워 계좌 · 정지 중에만)" };
            t["ATM exit mirroring"] = new[] { "ATM 出場單鏡像", "ATM 決済注文ミラーリング", "ATM 청산 주문 미러링" };
            t["Flat at limit"] = new[] { "達限平倉", "上限で全決済", "한도 도달 시 청산" };
            t["On divergence"] = new[] { "分歧時", "ダイバージェンス時", "다이버전스 시" };
            t["Notify"] = new[] { "通知", "通知", "알림" };
            t["Flatten once"] = new[] { "平倉一次", "一度だけ全決済", "1회 청산" };
            t["Max is still 1: a leader order larger than this is skipped entirely"] = new[] { "最大手數仍為 1：主帳戶下單手數大於此值時，該筆會被完全略過", "最大数量が 1 のまま：リーダーの注文数量がこれを超えると、その注文は完全にスキップされます", "최대 수량이 1인 상태: 리더 주문 수량이 이보다 크면 해당 주문이 완전히 건너뜁니다" };
            t["… and {0} more"] = new[] { "… 另有 {0} 項", "… ほか {0} 件", "… 외 {0}개" };
            t["Which setting to change on highlighted accounts"] = new[] { "要變更已選取帳戶的哪項設定", "選択中の口座で変更する設定", "선택한 계좌에서 변경할 설정" };
            t["Value for the highlighted accounts"] = new[] { "已選取帳戶的值", "選択中の口座に対する値", "선택한 계좌의 값" };
            t["Apply the chosen setting to the highlighted follower accounts"] = new[] { "將所選設定套用至已選取的跟單帳戶", "選択した設定を選択中のフォロワー口座に適用", "선택한 설정을 선택한 팔로워 계좌에 적용" };
            t["Max contracts"] = new[] { "手數上限", "最大枚数", "최대 계약 수" };
            t["Ratio for the highlighted accounts · plain positive number like 1 or 0.5"] = new[] { "已選取帳戶的比例 · 正數，例如 1 或 0.5", "選択中の口座の比率 · 1 や 0.5 などの正の数", "선택한 계좌의 비율 · 1 또는 0.5 같은 양수" };
            t["Max contracts for the highlighted accounts · whole number >= 1"] = new[] { "已選取帳戶的手數上限 · 整數，至少 1", "選択中の口座の最大枚数 · 1 以上の整数", "선택한 계좌의 최대 계약 수 · 1 이상의 정수" };
            t["Email alerts (through NinjaTrader's email share service)"] = new[] { "電郵提醒（經 NinjaTrader 電郵分享服務）", "メール通知（NinjaTrader のメール共有サービス経由）", "이메일 알림 (NinjaTrader 이메일 공유 서비스 사용)" };
            t["Send alerts to this address · empty = off"] = new[] { "提醒寄往此地址 · 留空 = 關閉", "この宛先に通知 · 空欄 = オフ", "이 주소로 알림 · 비워 두면 끔" };
            t["Alert email address"] = new[] { "提醒電郵地址", "通知メールアドレス", "알림 이메일 주소" };
            t["To"] = new[] { "收件人", "宛先", "받는 사람" };
            t["Account locked"] = new[] { "帳戶已鎖定", "口座ロック", "계좌 잠김" };
            t["Errors"] = new[] { "錯誤", "エラー", "오류" };
            t["Target / daily loss hit"] = new[] { "達到目標／每日虧損", "目標／日次損失に到達", "목표/일일 손실 도달" };
            t["Leader disconnected"] = new[] { "主帳戶斷線", "リーダー切断", "리더 연결 끊김" };
            t["Email alert"] = new[] { "電郵提醒", "メール通知", "이메일 알림" };
            t["Save"] = new[] { "儲存", "保存", "저장" };
            t["Save the email alert settings"] = new[] { "儲存電郵提醒設定", "メール通知の設定を保存", "이메일 알림 설정 저장" };
            t["Send test"] = new[] { "寄出測試", "テスト送信", "테스트 보내기" };
            t["Send one test mail now through NinjaTrader's default email share service"] = new[] { "立即經 NinjaTrader 預設電郵分享服務寄出一封測試郵件", "NinjaTrader の既定メール共有サービスで今すぐテストメールを 1 通送信", "NinjaTrader 기본 이메일 공유 서비스로 지금 테스트 메일 1통 보내기" };
            t["Set up an email share service in NinjaTrader: Tools > Options > General > Share services. KINFX stores no password. Alerts never place, change or cancel orders."] = new[] { "請先在 NinjaTrader 設定電郵分享服務：Tools > Options > General > Share services。KINFX 不儲存任何密碼。提醒絕不會下單、改單或取消委託。", "NinjaTrader でメール共有サービスを設定してください：Tools > Options > General > Share services。KINFX はパスワードを保存しません。通知が注文の発注・変更・取消を行うことはありません。", "NinjaTrader에서 이메일 공유 서비스를 설정하세요: Tools > Options > General > Share services. KINFX는 비밀번호를 저장하지 않습니다. 알림은 주문을 내거나 변경하거나 취소하지 않습니다." };
            t["Not saved: enter one plain email address like name@example.com"] = new[] { "未儲存：請輸入一個電郵地址，例如 name@example.com", "保存されていません：name@example.com のようなメールアドレスを 1 つ入力してください", "저장 안 됨: name@example.com 같은 이메일 주소를 하나 입력하세요" };
            t["Saved. Alerts are on."] = new[] { "已儲存。提醒已開啟。", "保存しました。通知はオンです。", "저장됨. 알림이 켜져 있습니다." };
            t["Saved. Alerts are off."] = new[] { "已儲存。提醒已關閉。", "保存しました。通知はオフです。", "저장됨. 알림이 꺼져 있습니다." };
            t["Enter one plain email address like name@example.com first."] = new[] { "請先輸入一個電郵地址，例如 name@example.com。", "先に name@example.com のようなメールアドレスを 1 つ入力してください。", "먼저 name@example.com 같은 이메일 주소를 하나 입력하세요." };
            t["Test handed to NinjaTrader. Check your inbox; if nothing arrives, check Tools > Options > General > Share services."] = new[] { "測試已交給 NinjaTrader。請查看收件匣；如未收到，請檢查 Tools > Options > General > Share services。", "テストを NinjaTrader に渡しました。受信箱を確認してください。届かない場合は Tools > Options > General > Share services を確認してください。", "테스트를 NinjaTrader에 넘겼습니다. 받은편지함을 확인하세요. 오지 않으면 Tools > Options > General > Share services를 확인하세요." };
            t["Email not sent: "] = new[] { "電郵未寄出：", "メール未送信：", "이메일 미발송: " };
            t["Email alerts on: {0}"] = new[] { "電郵提醒已開啟：{0}", "メール通知オン：{0}", "이메일 알림 켜짐: {0}" };
            t["Email alerts off."] = new[] { "電郵提醒已關閉。", "メール通知オフ。", "이메일 알림 꺼짐." };
            t["Email test handed to NinjaTrader for {0}; check the inbox and NinjaTrader's log."] = new[] { "測試電郵已交給 NinjaTrader（{0}）；請查看收件匣及 NinjaTrader 日誌。", "テストメールを NinjaTrader に渡しました（{0}）。受信箱と NinjaTrader のログを確認してください。", "테스트 메일을 NinjaTrader에 넘겼습니다 ({0}). 받은편지함과 NinjaTrader 로그를 확인하세요." };
            t["Email alert not sent (blocked by NinjaTrader share service): {0}"] = new[] { "電郵提醒未寄出（NinjaTrader 分享服務拒絕）：{0}", "メール通知未送信（NinjaTrader 共有サービスが拒否）：{0}", "이메일 알림 미발송 (NinjaTrader 공유 서비스 거부): {0}" };
            t["Resume new entries"] = new[] { "恢復新進場", "新規エントリーを再開", "신규 진입 재개" };
            t["Resume new entries after a pause · entries the leader opened while paused are NOT copied"] = new[] { "暫停後恢復新進場 · 暫停期間主帳戶的進場不會補跟", "一時停止後に新規エントリーを再開 · 停止中のリーダーのエントリーはコピーされません", "일시정지 후 신규 진입 재개 · 일시정지 중 리더 진입은 복사되지 않음" };
            t["Re-follow closed accounts"] = new[] { "重新跟隨已平倉帳戶", "決済済み口座を再フォロー", "청산된 계좌 다시 팔로우" };
            t["Re-follow closed accounts ({0})"] = new[] { "重新跟隨已平倉帳戶（{0}）", "決済済み口座を再フォロー（{0}）", "청산된 계좌 다시 팔로우 ({0})" };
            t["Tick again every follower that closed after a copied exit and is flat, connected and unlocked. Only LATER new entries are copied; nothing is caught up."] = new[] { "重新勾選所有因跟隨出場而平倉、且無持倉、已連線、未鎖定的跟單帳戶。只會跟隨之後的新進場，不會補單。", "コピーした決済で決済済みとなり、ノーポジション・接続中・未ロックのフォロワーを再度チェックします。以後の新規エントリーのみコピーし、追いかけ注文はしません。", "복사된 청산으로 청산되었고 포지션 없음·연결됨·잠금 해제된 팔로워를 다시 체크합니다. 이후 신규 진입만 복사하며 따라잡기 주문은 없습니다." };
            t["Auto re-follow"] = new[] { "自動重新跟隨", "自動再フォロー", "자동 다시 팔로우" };
            t["Auto re-follow: after this account's copied exit completes and the leader is flat, tick it again automatically. Only later new entries are copied. Off = re-tick by hand."] = new[] { "自動重新跟隨：此帳戶的跟隨出場完成且主帳戶已無持倉後，自動重新勾選。只會跟隨之後的新進場。關閉 = 手動重新勾選。", "自動再フォロー：この口座のコピー決済が完了し、リーダーがノーポジションになったら自動で再チェックします。以後の新規エントリーのみコピー。オフ = 手動で再チェック。", "자동 다시 팔로우: 이 계좌의 복사 청산이 끝나고 리더 포지션이 없으면 자동으로 다시 체크합니다. 이후 신규 진입만 복사. 끔 = 직접 다시 체크." };
            t["Resume NEW entries?\n\nEntries the leader opened while paused are NOT copied (no catch-up); only later new entries are. Locked or unticked followers stay as they are."] = new[] { "要恢復新進場嗎？\n\n暫停期間主帳戶的進場不會補跟；只會跟隨之後的新進場。已鎖定或未勾選的跟單帳戶維持不變。", "新規エントリーを再開しますか？\n\n停止中のリーダーのエントリーはコピーしません（追いかけなし）。以後の新規エントリーのみコピーします。ロック中・未チェックのフォロワーはそのままです。", "신규 진입을 재개할까요?\n\n일시정지 중 리더 진입은 복사하지 않습니다(따라잡기 없음). 이후 신규 진입만 복사합니다. 잠긴 계좌나 체크 해제된 팔로워는 그대로입니다." };
            t["Resume cancelled; still paused."] = new[] { "已取消恢復；仍然暫停。", "再開を取り消しました。一時停止のままです。", "재개 취소됨. 계속 일시정지 상태입니다." };
            t["Re-follow: no closed account is flat, connected and unlocked."] = new[] { "重新跟隨：沒有無持倉、已連線且未鎖定的已平倉帳戶。", "再フォロー：ノーポジション・接続中・未ロックの決済済み口座はありません。", "다시 팔로우: 포지션 없음·연결됨·잠금 해제된 청산 계좌가 없습니다." };
            t["Tick {0} closed account(s) again?\n{1}\n\nOnly LATER new entries are copied; nothing is caught up. Each account is checked again (flat, connected, unlocked)."] = new[] { "要重新勾選 {0} 個已平倉帳戶嗎？\n{1}\n\n只會跟隨之後的新進場，不會補單。每個帳戶會再檢查一次（無持倉、已連線、未鎖定）。", "決済済み口座 {0} 件を再チェックしますか？\n{1}\n\n以後の新規エントリーのみコピーし、追いかけ注文はしません。各口座を再確認します（ノーポジション・接続中・未ロック）。", "청산된 계좌 {0}개를 다시 체크할까요?\n{1}\n\n이후 신규 진입만 복사하며 따라잡기 주문은 없습니다. 각 계좌를 다시 확인합니다(포지션 없음·연결됨·잠금 해제)." };
            t["Re-follow cancelled; nothing changed."] = new[] { "已取消重新跟隨；沒有任何變更。", "再フォローを取り消しました。変更はありません。", "다시 팔로우 취소됨. 변경 사항 없음." };
            t["Re-follow: {0} — only later new entries are copied."] = new[] { "重新跟隨：{0} — 只會跟隨之後的新進場。", "再フォロー：{0} — 以後の新規エントリーのみコピー。", "다시 팔로우: {0} — 이후 신규 진입만 복사." };
            t["Auto re-follow: {0} — only later new entries are copied."] = new[] { "自動重新跟隨：{0} — 只會跟隨之後的新進場。", "自動再フォロー：{0} — 以後の新規エントリーのみコピー。", "자동 다시 팔로우: {0} — 이후 신규 진입만 복사." };
            t["Auto re-follow error: {0}"] = new[] { "自動重新跟隨錯誤：{0}", "自動再フォローエラー：{0}", "자동 다시 팔로우 오류: {0}" };
            t["Pause new entries at the boundary (off = notice only)"] = new[] { "於交易日分界暫停新進場（關閉 = 只作提示）", "境界で新規エントリーを一時停止（オフ = 通知のみ）", "경계 시각에 신규 진입 일시정지 (끔 = 알림만)" };
            t["Trading-day boundary {0} {1}:00 (DST aware). Notice only: entries NOT paused. Baseline / latch NOT auto-reset."] = new[] { "交易日界線 {0} {1}:00（已考慮夏令時間）。只作提示：新進場未暫停。基準與鎖定不會自動重設。", "取引日の境界 {0} {1}:00（夏時間対応）。通知のみ：新規エントリーは停止していません。基準値・ロックは自動リセットされません。", "거래일 경계 {0} {1}:00 (서머타임 반영). 알림만: 신규 진입은 일시정지되지 않았습니다. 기준값/잠금은 자동 초기화되지 않습니다." };
            t["Resumed NEW entries. Leader entries seen while paused are NOT copied; only later new entries are. Locked or unticked followers stay as they are."] = new[] { "已恢復新進場。暫停期間主帳戶的進場不會補跟；只會跟隨之後的新進場。已鎖定或未勾選的跟單帳戶維持不變。", "新規エントリーを再開しました。停止中のリーダーのエントリーはコピーしません。以後の新規エントリーのみコピーします。ロック中・未チェックのフォロワーはそのままです。", "신규 진입을 재개했습니다. 일시정지 중 리더 진입은 복사하지 않고 이후 신규 진입만 복사합니다. 잠긴 계좌나 체크 해제된 팔로워는 그대로입니다." };
            t["Resume refused: {0}."] = new[] { "拒絕恢復：{0}。", "再開を拒否：{0}。", "재개 거부: {0}." };
            t["no managed session"] = new[] { "沒有管理中的工作階段", "管理中のセッションがありません", "관리 중인 세션 없음" };
            t["entries are already on"] = new[] { "新進場已經開啟", "新規エントリーはすでにオンです", "신규 진입이 이미 켜져 있음" };
            t["entries were stopped by a safety block, not by a pause; Stop when flat, then Start"] = new[] { "新進場是被安全封鎖停止，不是暫停；請在無持倉時停止，再重新開始", "新規エントリーは一時停止ではなく安全ブロックで停止しました。ノーポジションで停止してから開始してください", "신규 진입은 일시정지가 아닌 안전 차단으로 중지되었습니다. 포지션이 없을 때 중지 후 다시 시작하세요" };
            t["flatten / unresolved execution evidence / persistence failure"] = new[] { "平倉中／未解決的成交紀錄／儲存失敗", "決済中／未解決の約定記録／保存失敗", "청산 중/미해결 체결 기록/저장 실패" };
            t["leader disconnected"] = new[] { "主帳戶已斷線", "リーダー切断", "리더 연결 끊김" };
            t["session history bound reached"] = new[] { "工作階段紀錄已達上限", "セッション履歴の上限に到達", "세션 기록 한도 도달" };
            t["a follower has an unresolved provider fault or flatten"] = new[] { "有跟單帳戶的券商錯誤或平倉尚未解決", "フォロワーに未解決のプロバイダー障害または決済があります", "팔로워에 미해결 공급자 오류 또는 청산이 있음" };
            t["Resume refused: entries were stopped by a safety block, not by a pause; Stop when flat, then Start."] = new[] { "拒絕恢復：新進場是被安全封鎖停止，不是暫停；請在無持倉時停止，再重新開始。", "再開を拒否：新規エントリーは一時停止ではなく安全ブロックで停止しました。ノーポジションで停止してから開始してください。", "재개 거부: 신규 진입은 일시정지가 아닌 안전 차단으로 중지되었습니다. 포지션이 없을 때 중지 후 다시 시작하세요." };
            t["Closed · re-follow"] = new[] { "已平倉 · 待重新跟隨", "決済済み · 再フォロー待ち", "청산됨 · 다시 팔로우 대기" };
            t["Trading-day boundary"] = new[] { "交易日分界", "取引日の境界", "거래일 경계" };
            t["Re-follow"] = new[] { "重新跟隨", "再フォロー", "다시 팔로우" };
            t["Closed"] = new[] { "已平倉", "決済済み", "청산됨" };
            t["Info"] = new[] { "資訊", "情報", "정보" };
            t["Order"] = new[] { "委託", "注文", "주문" };
            t["Warn"] = new[] { "警告", "警告", "경고" };
            t["Lock"] = new[] { "鎖定", "ロック", "잠금" };
            t["General"] = new[] { "一般", "一般", "일반" };
            t["Session"] = new[] { "連線階段", "セッション", "세션" };
            t["Accounts"] = new[] { "帳戶設定", "口座設定", "계좌 설정" };
            t["Account"] = new[] { "帳戶", "口座", "계좌" };
            t["Level"] = new[] { "等級", "レベル", "레벨" };
            t["Time"] = new[] { "時間", "時刻", "시간" };
            t["Category"] = new[] { "分類", "分類", "분류" };
            t["Message"] = new[] { "訊息", "メッセージ", "메시지" };
            t["Auto-scroll"] = new[] { "自動捲動", "自動スクロール", "자동 스크롤" };
            t["Plain text"] = new[] { "純文字", "プレーンテキスト", "일반 텍스트" };
            t["Export (account names masked)"] = new[] { "匯出（帳戶名稱已遮蔽）", "エクスポート（口座名をマスク）", "내보내기 (계정명 마스킹)" };
            t["Show only one severity level"] = new[] { "僅顯示一種嚴重程度", "1つの重要度のみ表示", "심각도 하나만 표시" };
            t["Show only one account"] = new[] { "僅顯示一個帳戶", "1つの口座のみ表示", "계정 하나만 표시" };
            t["Search the log text"] = new[] { "搜尋日誌內容", "ログのテキストを検索", "로그 텍스트 검색" };
            t["Write this log to a file with account names masked"] = new[] { "將此日誌寫入檔案，帳戶名稱已遮蔽", "口座名をマスクしてこのログをファイルに書き出す", "계정명을 마스킹하여 이 로그를 파일로 저장" };
            t["Log exported to {0} (account names masked)."] = new[] { "日誌已匯出至 {0}（帳戶名稱已遮蔽）。", "ログを {0} にエクスポートしました（口座名はマスク済み）。", "로그를 {0}에 내보냈습니다(계정명 마스킹됨)." };
            t["Log export failed: {0}"] = new[] { "日誌匯出失敗：{0}", "ログのエクスポートに失敗: {0}", "로그 내보내기 실패: {0}" };
            t["Log file write failed (daily log disabled for this session): {0}"] = new[] { "日誌檔案寫入失敗（本次工作階段停用每日日誌）：{0}", "ログファイルの書き込みに失敗（このセッションでは日次ログを無効化）: {0}", "로그 파일 쓰기 실패(이 세션의 일일 로그 비활성화): {0}" };
            t["Dry Run"] = new[] { "模擬執行", "ドライラン", "모의 실행" };
            t["Issues ({0})"] = new[] { "問題 ({0})", "問題 ({0})", "문제 ({0})" };
            t["Issues & Reconciliation"] = new[] { "問題與核對", "問題と照合", "문제 및 대조" };
            t["Instrument"] = new[] { "合約", "銘柄", "종목" };
            t["Pick ▾"] = new[] { "選擇 ▾", "選択 ▾", "선택 ▾" };
            t["Use"] = new[] { "使用", "使用", "사용" };
            t["▶ Start Copying"] = new[] { "▶ 開始跟單", "▶ コピー開始", "▶ 복사 시작" };
            t["⏸ Pause Entries"] = new[] { "⏸ 暫停新單", "⏸ 新規注文を一時停止", "⏸ 신규 진입 일시 정지" };
            t["▶ Resume"] = new[] { "▶ 繼續跟單", "▶ 再開", "▶ 재개" };
            t["■ Stop"] = new[] { "■ 停止", "■ 停止", "■ 중지" };
            t["↻ Refresh"] = new[] { "↻ 重新整理", "↻ 更新", "↻ 새로 고침" };
            t["Active / Selected"] = new[] { "跟單中／已選取", "稼働中 / 選択済み", "활성 / 선택" };
            t["Paused / Locked"] = new[] { "已暫停／已鎖定", "一時停止 / ロック", "일시 정지 / 잠김" };
            t["Unprotected Lots"] = new[] { "未受保護口數", "未保護の枚数", "보호되지 않은 계약 수" };
            t["Follower P/L"] = new[] { "跟單帳戶損益", "フォロワー損益", "팔로워 손익" };
            t["Search"] = new[] { "搜尋", "検索", "검색" };
            t["Search accounts"] = new[] { "搜尋帳戶", "口座を検索", "계좌 검색" };
            t["Search log"] = new[] { "搜尋日誌", "ログを検索", "로그 검색" };
            t["Tick All"] = new[] { "全部勾選", "すべてオン", "모두 체크" };
            t["Untick All"] = new[] { "全部取消勾選", "すべてオフ", "모두 해제" };
            t["Group by Firm"] = new[] { "按公司分組", "会社別に表示", "회사별 그룹화" };
            t["Columns ▾"] = new[] { "欄位 ▾", "列の表示 ▾", "열 선택 ▾" };
            t["Size"] = new[] { "規模", "サイズ", "규모" };
            t["Actions"] = new[] { "操作", "操作", "작업" };
            t["Full Acct"] = new[] { "完整帳戶名稱", "口座名（全体）", "전체 계좌명" };
            t["Cap"] = new[] { "上限處理", "上限処理", "한도 처리" };
            t["P/L"] = new[] { "損益", "損益", "손익" };
            t["TP/SL"] = new[] { "止盈損", "TP/SL", "익절/손절" };
            t["Follow"] = new[] { "跟單", "フォロー", "팔로우" };
            t["Connection"] = new[] { "連線", "接続", "연결" };
            t["Pause"] = new[] { "暫停", "一時停止", "일시 정지" };
            t["Resume"] = new[] { "繼續", "再開", "재개" };
            t["Edit"] = new[] { "編輯", "編集", "편집" };
            t["Fix {0}"] = new[] { "固定 {0}", "固定 {0}", "고정 {0}" };
            t["{0} · max {1}"] = new[] { "{0} · 上限 {1}", "{0} · 最大 {1}", "{0} · 최대 {1}" };
            t["Other"] = new[] { "其他", "その他", "기타" };
            t["Bulk Apply"] = new[] { "批量套用", "一括適用", "일괄 적용" };
            t["Bulk Apply..."] = new[] { "批量套用…", "一括適用…", "일괄 적용…" };
            t["Re-follow Closed"] = new[] { "重新跟單已平倉帳戶", "決済済み口座を再開", "청산 계좌 다시 팔로우" };
            t["Re-follow Closed ({0})"] = new[] { "重新跟單已平倉帳戶 ({0})", "決済済み口座を再開 ({0})", "청산 계좌 다시 팔로우 ({0})" };
            t["Flatten Selected"] = new[] { "平倉所選帳戶", "選択した口座を決済", "선택 계좌 청산" };
            t["Flatten Followers"] = new[] { "平倉跟單帳戶", "フォロワーを一括決済", "팔로워 계좌 청산" };
            t["Flatten"] = new[] { "平倉", "決済", "청산" };
            t["Include leader"] = new[] { "包括主帳戶", "リーダーを含める", "리더 포함" };
            t["Flatten {0} on {1} accounts?"] = new[] { "要為以下 {1} 個帳戶平倉 {0} 嗎？", "以下の {1} 口座で {0} を決済しますか？", "아래 {1}개 계좌에서 {0} 포지션을 청산할까요?" };
            t["{0} highlighted · {1} ticked"] = new[] { "已反白 {0} 個 · 已勾選 {1} 個", "選択行 {0} · チェック済み {1}", "선택한 행 {0}개 · 체크한 계좌 {1}개" };
            t["Selected Account"] = new[] { "所選帳戶", "選択中の口座", "선택한 계좌" };
            t["Selected accounts ({0})"] = new[] { "所選帳戶 ({0})", "選択中の口座 ({0})", "선택한 계좌 ({0})" };
            t["Copy Settings"] = new[] { "跟單設定", "コピー設定", "복사 설정" };
            t["Risk Limits"] = new[] { "風險限額", "リスク上限", "위험 한도" };
            t["Runtime State"] = new[] { "運行狀態", "稼働状況", "실행 상태" };
            t["Observed Baseline"] = new[] { "已記錄損益基準", "記録済みの損益基準値", "기록된 손익 기준값" };
            t["Local High-Water"] = new[] { "本機權益峰值", "ローカルの最高純資産額", "로컬 최고 순자산" };
            t["Lock / Reconciliation"] = new[] { "鎖定／核對", "ロック / 照合", "잠금 / 대조" };
            t["Edit Account"] = new[] { "編輯帳戶", "口座を編集", "계좌 편집" };
            t["Apply Preset"] = new[] { "套用範本", "プリセットを適用", "프리셋 적용" };
            t["Reset Baseline"] = new[] { "重設基準", "基準値をリセット", "기준값 재설정" };
            t["Reconcile / Unlock"] = new[] { "核對／解除鎖定", "照合 / ロック解除", "대조 / 잠금 해제" };
            t["Copy Defaults"] = new[] { "跟單預設", "コピーの初期設定", "복사 기본값" };
            t["Sizing Mode"] = new[] { "口數計算方式", "数量の指定方法", "수량 설정 방식" };
            t["Fixed"] = new[] { "固定口數", "固定枚数", "고정 수량" };
            t["Fixed Qty"] = new[] { "固定口數", "固定枚数", "고정 수량" };
            t["Rounding"] = new[] { "取整方式", "端数処理", "반올림 방식" };
            t["Floor"] = new[] { "向下取整", "切り捨て", "내림" };
            t["Nearest"] = new[] { "四捨五入", "四捨五入", "반올림" };
            t["Ceiling"] = new[] { "向上取整", "切り上げ", "올림" };
            t["Max Contracts"] = new[] { "持倉口數上限", "最大枚数", "최대 계약 수" };
            t["Cap Behavior"] = new[] { "超出上限時", "上限超過時の処理", "한도 초과 시" };
            t["Clamp"] = new[] { "減至上限", "上限までに制限", "한도까지 축소" };
            t["Skip"] = new[] { "略過整筆訂單", "注文全体をスキップ", "주문 전체 건너뛰기" };
            t["Mirror TP/SL"] = new[] { "同步止盈／止損單", "利確・損切り注文を同期", "익절·손절 주문 동기화" };
            t["Market exits still follow when Mirror TP/SL is off."] = new[] { "關閉同步止盈／止損單後，仍會同步市價平倉指令。", "利確・損切りの同期をオフにしても、成行決済はコピーされます。", "익절·손절 동기화를 꺼도 시장가 청산 주문은 복사됩니다." };
            t["Auto Re-follow"] = new[] { "自動重新跟單", "自動再フォロー", "자동 재팔로우" };
            t["Leader 1 / 2 / 5 → Follower {0}"] = new[] { "主帳戶 1 / 2 / 5 → 跟單帳戶 {0}", "リーダー 1 / 2 / 5 → フォロワー {0}", "리더 1 / 2 / 5 → 팔로워 {0}" };
            t["Save Defaults"] = new[] { "儲存預設值", "初期設定を保存", "기본값 저장" };
            t["Apply Defaults to Selected Followers"] = new[] { "將預設值套用至所選跟單帳戶", "選択中のフォロワーに初期設定を適用", "선택한 팔로워에 기본값 적용" };
            t["Risk & Presets"] = new[] { "風控與範本", "リスクとプリセット", "위험 및 프리셋" };
            t["Firm"] = new[] { "公司", "会社", "회사" };
            t["Plan"] = new[] { "方案", "プラン", "플랜" };
            t["Data {0} · Verify current firm rules. The evaluation target is not a daily target."] = new[] { "資料日期 {0}。請核對公司最新規則。考核目標並非每日目標。", "データ基準日 {0}。各社の最新規則をご確認ください。評価目標は日次目標とは異なります。", "자료 기준일 {0}. 회사의 최신 규정을 확인하세요. 평가 목표와 일일 목표는 다릅니다." };
            t["Target {0} · Drawdown {1} · DLL {2} · Mini cap {3}"] = new[] { "考核目標 {0} · 回撤 {1} · 每日虧損上限 {2} · 迷你合約上限 {3}", "評価目標 {0} · ドローダウン {1} · 日次損失上限 {2} · ミニ上限 {3}", "평가 목표 {0} · 낙폭 {1} · 일일 손실 한도 {2} · 미니 한도 {3}" };
            t["Max {0} → {1} · DLL {2} → {3} · Distance {4} · Consistency {5}% · Local trail off"] = new[] { "口數上限 {0} → {1} · 每日虧損上限 {2} → {3} · 距離 {4} · 一致性 {5}% · 關閉本機追蹤", "最大枚数 {0} → {1} · 日次損失上限 {2} → {3} · 幅 {4} · 一貫性 {5}% · ローカルトレールはオフ", "최대 수량 {0} → {1} · 일일 손실 한도 {2} → {3} · 간격 {4} · 일관성 {5}% · 로컬 추적 꺼짐" };
            t["Apply optional soft DLL"] = new[] { "套用可選的每日虧損軟上限", "任意の日次損失ソフト上限を適用", "선택 사항인 일일 손실 소프트 한도 적용" };
            t["Apply to Selected Accounts"] = new[] { "套用至所選帳戶", "選択中の口座に適用", "선택한 계좌에 적용" };
            t["Save All Settings"] = new[] { "儲存全部設定", "すべての設定を保存", "모든 설정 저장" };
            t["Session & Trading Day"] = new[] { "交易日與確認", "セッションと取引日", "세션 및 거래일" };
            t["Confirm before Start"] = new[] { "開始跟單前確認", "開始前に確認", "시작 전 확인" };
            t["Confirm before Resume"] = new[] { "繼續跟單前確認", "再開前に確認", "재개 전 확인" };
            t["Confirm before Flat (row)"] = new[] { "單一帳戶平倉前確認", "個別決済の前に確認", "개별 계좌 청산 전 확인" };
            t["Confirm before Flatten Scope"] = new[] { "批量平倉前確認", "一括決済の前に確認", "일괄 청산 전 확인" };
            t["Windows Timezone ID"] = new[] { "Windows 時區識別碼", "Windows タイムゾーン ID", "Windows 표준 시간대 ID" };
            t["Reset Hour (0–23)"] = new[] { "日界時間（0–23 時）", "日付切替時刻（0～23 時）", "거래일 변경 시각(0~23시)" };
            t["Boundary Action"] = new[] { "交易日切換時", "取引日切替時の動作", "거래일 변경 시 동작" };
            t["Notify only"] = new[] { "僅發出通知", "通知のみ", "알림만" };
            t["Save Day Settings"] = new[] { "儲存交易日設定", "取引日設定を保存", "거래일 설정 저장" };
            t["Reset Baselines (when flat)"] = new[] { "重設基準（須已平倉）", "基準値をリセット（建玉なしの場合）", "기준값 재설정(포지션이 없을 때)" };
            t["Reset observed P/L baselines on {0}? Locks and high-water marks remain."] = new[] { "要重設 {0} 的損益基準嗎？鎖定及權益峰值會保留。", "{0} の損益基準値をリセットしますか？ロックと最高純資産額は維持されます。", "{0}의 손익 기준값을 재설정할까요? 잠금 및 최고 순자산은 유지됩니다." };
            t["Alerts & Display"] = new[] { "提醒與顯示", "通知と表示", "알림 및 표시" };
            t["Play sound alerts"] = new[] { "播放提示音", "通知音を鳴らす", "알림음 재생" };
            t["Enable Email Alerts"] = new[] { "啟用電郵提醒", "メール通知を有効にする", "이메일 알림 사용" };
            t["Cooldown seconds"] = new[] { "冷卻時間（秒）", "通知間隔（秒）", "알림 대기 시간(초)" };
            t["Send Test"] = new[] { "發送測試電郵", "テスト送信", "테스트 발송" };
            t["Set up the default email service in NinjaTrader → Tools → Options → General → Share services."] = new[] { "請在 NinjaTrader → Tools → Options → General → Share services 設定預設電郵服務。", "NinjaTrader → Tools → Options → General → Share services で既定のメールサービスを設定してください。", "NinjaTrader → Tools → Options → General → Share services에서 기본 이메일 서비스를 설정하세요." };
            t["Display"] = new[] { "顯示", "表示", "표시" };
            t["Drift warning ticks"] = new[] { "偏差警示跳數", "乖離警告のティック数", "괴리 경고 틱 수" };
            t["Show currency symbol"] = new[] { "顯示貨幣符號", "通貨記号を表示", "통화 기호 표시" };
            t["Reset Columns to Default"] = new[] { "還原預設欄位", "列を初期設定に戻す", "열 기본값 복원" };
            t["Settings folder"] = new[] { "設定資料夾", "設定フォルダー", "설정 폴더" };
            t["Copy Selected"] = new[] { "複製所選內容", "選択内容をコピー", "선택 항목 복사" };
            t["Export (Masked)"] = new[] { "匯出（已遮蔽）", "マスクして出力", "내보내기(마스킹)" };
            t["Clear Log"] = new[] { "清除日誌", "ログを消去", "로그 지우기" };
            t["View Logs"] = new[] { "查看日誌", "ログを表示", "로그 보기" };
            t["No issues"] = new[] { "沒有待處理問題", "問題はありません", "문제 없음" };
            t["Unlock"] = new[] { "解除鎖定", "ロック解除", "잠금 해제" };
            t["Unlock All Eligible"] = new[] { "解除所有符合條件的鎖定", "条件を満たす口座をすべて解除", "조건을 충족한 모든 계좌 잠금 해제" };
            t["Daily Target"] = new[] { "每日盈利目標", "日次利益目標", "일일 수익 목표" };
            t["Daily Loss"] = new[] { "每日虧損上限", "日次損失上限", "일일 손실 한도" };
            t["Flat on Limit"] = new[] { "達限時平倉", "上限到達時に決済", "한도 도달 시 청산" };
            t["Equity Floor"] = new[] { "權益下限", "純資産の下限", "순자산 하한" };
            t["Local Trailing DD · distance"] = new[] { "本機追蹤回撤距離", "ローカルトレールの下落幅", "로컬 추적 낙폭 간격" };
            t["Consistency (%)"] = new[] { "一致性（%）", "一貫性（%）", "일관성(%)" };
            t["Best Day"] = new[] { "最佳單日盈利", "最大日次利益", "최고 일일 수익" };
            t["Total Profit"] = new[] { "累計盈利", "累計利益", "누적 수익" };
            t["Amounts use the account currency. Consistency is advisory."] = new[] { "金額以帳戶貨幣計算。一致性僅供參考。", "金額は口座通貨で表示されます。一貫性は参考値です。", "금액은 계좌 통화 기준입니다. 일관성은 참고용입니다." };
            t["Save Changes"] = new[] { "儲存變更", "変更を保存", "변경 사항 저장" };
            t["Copy from Leader"] = new[] { "從主帳戶複製", "リーダーからコピー", "리더에서 복사" };
            t["{0} accounts will change · 0 identities or risk histories overwritten"] = new[] { "將變更 {0} 個帳戶 · 不會覆寫任何帳戶識別資料或風險記錄", "{0} 口座を変更 · 口座情報とリスク履歴の上書きは 0 件", "계좌 {0}개 변경 · 계좌 식별 정보 및 위험 이력 덮어쓰기 0건" };
            t["Apply Changes"] = new[] { "套用變更", "変更を適用", "변경 사항 적용" };
            t["Apply changes to {0} accounts?"] = new[] { "要將變更套用至 {0} 個帳戶嗎？", "{0} 口座に変更を適用しますか？", "계좌 {0}개에 변경 사항을 적용할까요?" };
            t["Check quantities and limits. Use a decimal point."] = new[] { "請檢查口數及限額。小數請使用小數點。", "枚数と上限を確認し、小数点にはピリオドを使ってください。", "수량과 한도를 확인하세요. 소수점은 마침표로 입력하세요." };
            t["Check account values, day, drift and alert settings."] = new[] { "請檢查帳戶數值、交易日、偏差及提醒設定。", "口座の数値、取引日、乖離、通知の設定を確認してください。", "계좌 값, 거래일, 괴리 및 알림 설정을 확인하세요." };
            t["Reconcile"] = new[] { "核對", "照合", "대조" };
            t["Request ID"] = new[] { "請求識別碼", "リクエスト ID", "요청 ID" };
            t["Provider Position"] = new[] { "供應商持倉", "接続先の建玉", "공급자 포지션" };
            t["Copier Owned Qty"] = new[] { "跟單程式管理口數", "コピー管理枚数", "복사기 관리 수량" };
            t["Working Orders"] = new[] { "有效掛單", "有効注文", "미체결 주문" };
            t["In-Flight Provider Calls"] = new[] { "處理中的供應商請求", "処理中の接続先呼び出し", "처리 중인 공급자 호출" };
            t["Pending Callbacks"] = new[] { "待處理回報", "未処理のコールバック", "대기 중인 콜백" };
            t["Reason"] = new[] { "原因", "理由", "사유" };
            t["Confirm Verified Flat"] = new[] { "確認已核實平倉", "建玉なしを確認", "포지션 없음 확인" };
            t["Abandon Flatten"] = new[] { "放棄平倉請求", "決済要求を放棄", "청산 요청 포기" };
            t["Check the provider first. Abandoning a request does not cancel orders or flatten positions."] = new[] { "請先向供應商核實。放棄請求不會撤單或平倉。", "先に接続先で確認してください。要求を放棄しても注文の取消や決済は行われません。", "먼저 공급자 측에서 확인하세요. 요청을 포기해도 주문 취소나 포지션 청산이 실행되지 않습니다." };
            t["Pending"] = new[] { "待處理", "保留中", "대기 중" };
            t["Requested"] = new[] { "已提出請求", "要求済み", "요청됨" };
            t["Dispatching"] = new[] { "傳送中", "送信中", "전송 중" };
            t["AwaitingEvidence"] = new[] { "等待核實", "確認待ち", "확인 대기 중" };
            t["ConfirmedFlat"] = new[] { "已核實平倉", "決済確認済み", "청산 확인됨" };
            t["AcceptanceUnknown"] = new[] { "受理狀態不明", "受付状況不明", "접수 여부 불명" };
            t["ManualReconciliation"] = new[] { "須人工核對", "手動照合が必要", "수동 대조 필요" };
            t["Confirm"] = new[] { "確認", "確認", "확인" };
            t["Close"] = new[] { "關閉", "閉じる", "닫기" };
            t["Flatten acceptance unknown"] = new[] { "平倉請求受理狀態不明", "決済要求の受付状況不明", "청산 요청 접수 여부 불명" };
            t["Divergence"] = new[] { "持倉偏差", "建玉の乖離", "포지션 괴리" };
            t["Settings saved."] = new[] { "已儲存設定。", "設定を保存しました。", "설정을 저장했습니다." };
            t["Ratio rounds to 0 lots"] = new[] { "比例取整後為零口", "端数処理後の数量は 0 枚です", "비율 적용 후 수량이 0으로 반올림됩니다" };
            t["Over cap, entire entry skipped"] = new[] { "超出上限，略過整筆進場單", "上限超過のため新規注文をスキップ", "한도 초과로 신규 주문 전체를 건너뜁니다" };
            t["Clamped to remaining capacity of {0}"] = new[] { "已減至剩餘額度 {0} 口", "残りの上限 {0} 枚に調整", "남은 한도 {0}계약으로 축소" };
            t["No remaining capacity"] = new[] { "沒有剩餘額度", "残り枠なし", "남은 한도 없음" };
            t["Divergence must lock and notify"] = new[] { "持倉偏差時必須鎖定並通知。", "乖離時にはロックと通知が必要です。", "괴리 발생 시 잠금 및 알림이 필요합니다." };
            t["Start copying to exactly {0} follower account(s) on {1}?\n\n{2}\n\nLocal copier guards only. No adoption; all selected accounts must be flat / no working instrument orders."] = new[] { "要為以下 {0} 個帳戶開始跟單 {1} 嗎？\n\n{2}\n\n風控僅在本機執行。所有所選帳戶均須已平倉，且該合約沒有有效掛單。", "{1} を次の {0} 口座にコピーしますか？\n\n{2}\n\nリスク管理はローカルで動作します。選択した全口座で、この銘柄の建玉と有効注文がないことを確認してください。", "다음 {0}개 계좌에서 {1} 복사를 시작할까요?\n\n{2}\n\n위험 관리는 로컬에서만 작동합니다. 선택한 모든 계좌에 이 종목의 포지션과 미체결 주문이 없어야 합니다." };
            t["Settings NOT saved: correct invalid per-account values first."] = new[] { "設定未儲存，請先更正無效的帳戶設定。", "設定を保存できません。口座の入力値を修正してください。", "설정을 저장하지 못했습니다. 계좌 입력값을 수정하세요." };
            t["Choose a leader."] = new[] { "請選擇主帳戶。", "リーダーを選択してください。", "리더 계좌를 선택하세요." };
            t["Correct invalid settings before refreshing accounts."] = new[] { "請先更正設定，再重新整理帳戶。", "設定を修正してから口座を更新してください。", "설정을 수정한 후 계좌를 새로 고치세요." };
            t["Resolve the active session or pending flatten first."] = new[] { "請先處理目前的交易時段或待確認的平倉請求。", "現在のセッションまたは決済要求を先に処理してください。", "현재 세션이나 대기 중인 청산 요청을 먼저 처리하세요." };
            t["Flatten refused: refresh changed or ambiguous accounts."] = new[] { "拒絕平倉。帳戶已變更或名稱重複，請重新整理。", "口座が変更されたか重複しています。更新してから決済してください。", "계좌가 변경되었거나 중복되어 청산할 수 없습니다. 새로 고치세요." };
            t["Start refused: refresh changed or ambiguous accounts."] = new[] { "無法開始。帳戶已變更或名稱重複，請重新整理。", "口座が変更されたか重複しています。更新してから開始してください。", "계좌가 변경되었거나 중복되어 시작할 수 없습니다. 새로 고치세요." };
            t["Start refused: risk lock changed during confirmation."] = new[] { "確認期間風控鎖定狀態有變，無法開始。", "確認中にリスクロックが変わったため開始できません。", "확인 중 위험 잠금 상태가 바뀌어 시작할 수 없습니다." };
            t["Select follower accounts to flatten."] = new[] { "請選擇要平倉的跟單帳戶。", "決済するフォロワー口座を選択してください。", "청산할 팔로워 계좌를 선택하세요." };
            t["Flatten the leader separately in NinjaTrader."] = new[] { "請在 NinjaTrader 另行平倉主帳戶。", "リーダーは NinjaTrader で個別に決済してください。", "리더 계좌는 NinjaTrader에서 별도로 청산하세요." };
            t["Unprotected lots: {0}"] = new[] { "未受保護口數：{0}", "未保護の枚数：{0}", "보호되지 않은 계약 수 {0}" };
            t["PERSISTENCE ERROR — settings not saved: {0}"] = new[] { "儲存失敗，設定未儲存：{0}", "永続化エラー。設定を保存できませんでした。{0}", "저장 오류로 설정이 저장되지 않았습니다. {0}" };
            t["Unreadable settings. Start blocked to preserve the original file."] = new[] { "無法讀取設定。為保留原始檔案，已阻止開始跟單。", "設定を読み取れません。元のファイルを保護するため開始できません。", "설정을 읽을 수 없습니다. 원본 파일을 보호하기 위해 시작을 차단했습니다." };
            t["Resolve session and pending flatten before unlocking."] = new[] { "解除鎖定前，請先處理目前的交易時段及待確認的平倉請求。", "ロック解除前にセッションと保留中の決済を解決してください。", "세션과 대기 중인 청산 요청을 처리한 후 잠금을 해제하세요." };
            t["Resolve active session or flatten first"] = new[] { "請先處理目前的交易時段或平倉請求", "セッションまたは決済を先に処理してください", "활성 세션 또는 청산 요청을 먼저 처리하세요" };
            t["Reconciliation pending"] = new[] { "等待核對", "照合待ち", "대조 대기 중" };
            t["Cut"] = new[] { "剪下", "切り取り", "잘라내기" };
            t["Copy text"] = new[] { "複製", "コピー", "복사" };
            t["Paste"] = new[] { "貼上", "貼り付け", "붙여넣기" };
            t["Select All"] = new[] { "全選", "すべて選択", "모두 선택" };
            t["Optional"] = new[] { "可選", "任意", "선택 사항" };
            t["Combine Standard"] = new[] { "Combine 標準", "Combine 標準", "Combine 표준" };
            t["Start refused: pending flatten or account connection changed."] = new[] { "平倉請求仍待確認或帳戶連線有變，無法開始。", "決済要求が保留中、または口座の接続が変わったため開始できません。", "청산 요청이 대기 중이거나 계좌 연결이 변경되어 시작할 수 없습니다." };
            t["Start refused: select a connected leader, instrument and followers."] = new[] { "無法開始。請選擇已連線的主帳戶、合約及跟單帳戶。", "接続済みのリーダーとフォロワー、および銘柄を選択してください。", "연결된 리더, 종목과 팔로워 계좌를 선택하세요." };
            t["Flatten refused: no accounts or instrument."] = new[] { "請選擇要平倉的帳戶及合約。", "決済する口座と銘柄を選択してください。", "청산할 계좌와 종목을 선택하세요." };
            t["Flatten refused: invalid, duplicate or disconnected account."] = new[] { "帳戶無效、重複或已斷線，無法平倉。", "口座が無効、重複、または未接続のため決済できません。", "계좌가 유효하지 않거나 중복 또는 연결 해제되어 청산할 수 없습니다." };
            t["Flatten refused: session mode, leader or instrument mismatch."] = new[] { "執行模式、主帳戶或合約不符，無法平倉。", "実行モード、リーダー、銘柄が一致しないため決済できません。", "실행 모드, 리더 또는 종목이 일치하지 않아 청산할 수 없습니다." };
            t["{0}: verified flat refused — evidence not settled"] = new[] { "{0}：待處理的回報尚未完成，無法確認平倉。", "{0}：未確定の情報があるため決済を確認できません。", "{0} 확인 정보가 확정되지 않아 청산을 확인할 수 없습니다." };
            t["{0}: flatten abandonment refused — working orders remain"] = new[] { "{0}：尚有有效掛單，無法放棄平倉請求。", "{0}：有効注文が残っているため決済要求を放棄できません。", "{0} 미체결 주문이 남아 있어 청산 요청을 포기할 수 없습니다." };
            return t;
        }
        sealed class Pat { public string Key; public System.Text.RegularExpressions.Regex Regex; public int Holes; }
        static readonly System.Collections.Generic.List<Pat> Patterns = BuildPatterns();
        static System.Collections.Generic.List<Pat> BuildPatterns()
        {
            var list = new System.Collections.Generic.List<Pat>();
            foreach (var key in Table.Keys)
            {
                var holes = System.Text.RegularExpressions.Regex.Matches(key, @"\{(\d+)\}");
                if (holes.Count == 0) continue;
                var sb = new System.Text.StringBuilder("^"); int pos = 0; var seen = new System.Collections.Generic.HashSet<int>(); int max = -1;
                foreach (System.Text.RegularExpressions.Match h in holes)
                {
                    sb.Append(System.Text.RegularExpressions.Regex.Escape(key.Substring(pos, h.Index - pos)));
                    int n = int.Parse(h.Groups[1].Value, CultureInfo.InvariantCulture); if (n > max) max = n;
                    sb.Append(seen.Add(n) ? "(?<h" + n + ">.*?)" : "\\k<h" + n + ">");
                    pos = h.Index + h.Length;
                }
                sb.Append(System.Text.RegularExpressions.Regex.Escape(key.Substring(pos))).Append("$");
                if (seen.Count != max + 1) continue;
                list.Add(new Pat { Key = key, Regex = new System.Text.RegularExpressions.Regex(sb.ToString(), System.Text.RegularExpressions.RegexOptions.Singleline), Holes = max + 1 });
            }
            // Longer literal templates first so a specific sentence wins over a generic "Start refused: {0}".
            list.Sort((a, b) => b.Key.Length.CompareTo(a.Key.Length));
            return list;
        }
        public static int Count { get { return Table.Count; } }
        public static System.Collections.Generic.IEnumerable<string> Keys { get { return Table.Keys; } }
        public static string[] Row(string en) { string[] row; return Table.TryGetValue(en, out row) ? row : null; }
    }
// END LANG TABLE
// END KINFX PURE
    internal enum SessionState { Stopped, Copying, Paused, Error }
    internal enum FlattenState { Requested, Dispatching, AwaitingEvidence, ConfirmedFlat, AcceptanceUnknown, ManualReconciliation }
    internal enum CommandState { None, Queued, Sent, Acknowledged, AcceptanceUnknown, Rejected }
    internal sealed class DesiredOrderSpec
    {
        public readonly int Quantity;
        public readonly double LimitPrice, StopPrice;
        public DesiredOrderSpec(int quantity,double limit,double stop){Quantity=quantity;LimitPrice=limit;StopPrice=stop;}
        public bool Matches(int quantity,double limit,double stop)
        {return Quantity==quantity&&Math.Abs(LimitPrice-limit)<1e-9&&Math.Abs(StopPrice-stop)<1e-9;}
    }
    internal sealed class ReconciliationItem
    {
        public string RequestId, AccountKey, InstrumentKey, Reason;
        public int SessionGeneration, Position, Owned, WorkingOrders, ProviderCalls;
        public long PendingCallbacks;
        public ExecutionMode ExecutionMode;
        public DateTime RequestedUtc, LastEvidenceUtc;
        public FlattenState State;
        public bool Connected;
        public ReconciliationItem Copy(){return (ReconciliationItem)MemberwiseClone();}
    }
    internal sealed class SessionSnapshot
    {
        public SessionState State;
        public int Generation, Active, Paused, Locked, Unprotected;
        public bool Attached, CanResume, DryRun;
        public double FollowerPnl;
        public AccountTelemetry[] Followers=new AccountTelemetry[0];
        public ReconciliationItem LastFlatten;
        public ReconciliationItem[] Reconciliation=new ReconciliationItem[0];
        public string[] Issues=new string[0];
    }
    // Only the engine worker mutates requests. SessionOwnership arbitrates across windows.
    internal sealed class FlattenCoordinator
    {
        internal sealed class Request
        {
            public Account Target;
            public object Connection;
            public Instrument Instrument;
            public EngineAccount Follower;
            public SerialWorker Dispatcher;
            public EventHandler<OrderEventArgs> Observer;
            public bool DispatchComplete;
            public long LastCallbackTicks;
            public readonly ReconciliationItem Item=new ReconciliationItem();
        }
        readonly Dictionary<string,Request> pending=new Dictionary<string,Request>(StringComparer.Ordinal);
        public IEnumerable<Request> Pending {get{return pending.Values;}}
        public Request Find(string key){Request r;return pending.TryGetValue(key,out r)?r:null;}
        public Request Begin(Account target,Instrument inst,EngineAccount follower,int generation,ExecutionMode mode)
        {
            var r=new Request{Target=target,Connection=target.Connection,Instrument=inst,Follower=follower};
            var item=r.Item;
            item.RequestId=Guid.NewGuid().ToString("N");item.AccountKey=target.Name;item.InstrumentKey=inst.FullName;
            item.SessionGeneration=generation;item.ExecutionMode=mode;item.RequestedUtc=item.LastEvidenceUtc=DateTime.UtcNow;
            item.State=FlattenState.Requested;item.Reason="Awaiting provider evidence";
            pending.Add(target.Name,r);
            return r;
        }
        public void End(Request r){pending.Remove(r.Item.AccountKey);}
    }
    // Pin intent before applying the first cumulative fill. Never consult a follower to classify the leader.
    internal sealed class LeaderOrderLedger
    {
        sealed class Intent {public bool Exit, Terminal;public int Filled, Side;}
        readonly Dictionary<string,Intent> orders=new Dictionary<string,Intent>();
        long net;
        // A follower OCO may retire before its leader reports the fill. The leader
        // ledger still sees that execution even when the retired copy ignores updates.
        public int Filled(string id){return orders[id].Filled;}
        public bool Observe(OrderSnapshot s)
        {
            Intent order;
            if(!orders.TryGetValue(s.Id,out order))
            {
                int side=s.Action==OrderAction.Buy||s.Action==OrderAction.BuyToCover?1:-1;
                // A submitted opposite entry may have filled ahead of its execution callback.
                bool opposite=net!=0?Math.Sign(net)!=side:s.LeaderPosition!=0?Math.Sign(s.LeaderPosition)!=side:
                    orders.Values.Any(x=>!x.Exit&&!x.Terminal&&x.Side!=side);
                bool exit=s.Action==OrderAction.BuyToCover||
                    (s.Action!=OrderAction.SellShort&&(opposite||s.Action==OrderAction.Sell&&!string.IsNullOrEmpty(s.Oco)));
                order=new Intent{Exit=exit,Side=side};
                orders.Add(s.Id,order);
            }
            s.ExitResolved=order.Exit;
            if(order.Terminal&&!Order.IsTerminalState(s.State))return false;
            if(s.Filled>order.Filled){net+=(long)order.Side*(s.Filled-order.Filled);order.Filled=s.Filled;}
            order.Terminal|=Order.IsTerminalState(s.State);
            return true;
        }
    }
    internal sealed class AccountTelemetry
    {
        public long TradeCycleId;
        public int Owned, Unprotected;
        public bool Flattening,DryRun;
        public string Name, Currency, Connection, State, Reason;
        public double Baseline;
        public double Pnl, Equity, Realized, Unrealized, Sod, HighWater;
        public int Position, FollowGeneration, ProcessedFollowGeneration, SessionGeneration;
        public bool Locked, Paused, Following, DisablePending;
        // Following turned off by the engine because this follower completed its exit (closed; re-follow is explicit).
        public bool ExitCompleted;
        public string Direction;
    }
    internal sealed class EngineAccount
    {
        public Account Account;
        public RiskSettings Settings;
        public RiskLatch Latch;
        public volatile bool Paused, Flattening, ManualOff;
        public int PauseGeneration;
        public long TradeCycleId=1;
        public AccountTelemetry Latest;
        public object Connection;
        public string AccountKey;
        public volatile bool Following=true;
        public int FollowGeneration, ProcessedFollowGeneration;
        public bool DisablePending, ExitCompleted, Cancelling, EvidenceUnresolved, LateEntryCoverageWarning;
        public volatile bool AllocationUncertain;
        // Issue #4: provider calls for THIS account run on its own serial thread, so one stalled provider call cannot delay other accounts.
        // Engine state is still mutated only on the engine worker; completions are posted back to it.
        public SerialWorker Dispatcher;
        // Set on the ACCOUNT thread the moment any provider call for this account throws. Entry commands still queued behind it are not sent
        // (the engine-thread Lock arrives later), which preserves the old "after a failure no further entry is attempted" behaviour.
        public volatile bool ProviderFaulted;
        public string EvidenceReason;
        public readonly HashSet<string> Ignored=new HashSet<string>();
        // Orders that were already terminal when the session started (the platform reloads today's filled orders after a restart). They are history, never unknown live activity.
        readonly Dictionary<Order,KeyValuePair<OrderState,int>> historyWithoutId=new Dictionary<Order,KeyValuePair<OrderState,int>>();
        // Provider ids of that terminal history. After a reconnect NinjaTrader rebuilds the same filled history as NEW Order objects with the same id.
        // id -> the terminal state and filled quantity captured then. A rebuilt order is history only if id, state AND filled all match (more fills = new exposure).
        public readonly Dictionary<string,KeyValuePair<OrderState,int>> PreSessionTerminalIds=new Dictionary<string,KeyValuePair<OrderState,int>>(StringComparer.Ordinal);
        public bool KnownHistory(Order o,OrderState state,string providerId){return KnownHistory(o,state,providerId,o==null?0:o.Filled);}
        public bool KnownHistory(Order o,OrderState state,string providerId,int filled)
        {
            if(!Order.IsTerminalState(state))return false;
            KeyValuePair<OrderState,int> seen;
            if(string.IsNullOrEmpty(providerId))
            {
                if(o==null||!historyWithoutId.TryGetValue(o,out seen))return false;
            }
            else if(!PreSessionTerminalIds.TryGetValue(providerId,out seen))return false;
            return seen.Key==state&&seen.Value==filled;
        }
        public void AddHistory(Order o)
        {
            var seen=new KeyValuePair<OrderState,int>(o.OrderState,o.Filled);
            if(!Order.IsTerminalState(seen.Key))return;
            string id=o.OrderId;
            if(string.IsNullOrEmpty(id))historyWithoutId[o]=seen;
            else PreSessionTerminalIds[id]=seen;
        }
        // Copier orders left in Initialized before Start (never sent). Exempt from the unknown-order lock ONLY while they stay Initialized and unfilled.
        public readonly HashSet<Order> PreSessionGhost=new HashSet<Order>();
        public bool LimitFlattenSent; // FlatOnLimit already used this session. Backstop: the "!was" edge already fires it once, as no in-session unlock exists (mutant l4 shows the flag alone is redundant today).
        // When the last follower fill evidence arrived. NinjaTrader raises the order Filled callback ~10 ms BEFORE the PositionUpdate, so for a moment the ledger and Position disagree.
        public DateTime LastFillUtc=DateTime.MinValue;
        // FlatOffset credits the ledger once the provider proves the account flat: the close order is not a copier link, so without it owned exposure never returns to 0.
        public DateTime LastOrderEventUtc=DateTime.MinValue;
        public int FlatOffset;
        // Set when a leader exit was dropped as "nothing to close". A fill of an entry that arrives LATER means the account now holds lots that no copied exit covers.
        public bool ExitDroppedNothingToClose;
        // Sequence of that dropped exit: only an entry copied BEFORE it can be the uncovered late fill; an entry copied after it is a new trade.
        public int ExitDroppedAtSequence;
        public double HighWater;
        public readonly Dictionary<string,ExitGroup> ExitGroups=new Dictionary<string,ExitGroup>();
        // Per-cycle preview ledger. Reuse the orderless links keyed by leader id,
        // never populate a follower Order or record synthetic execution evidence.
        public readonly List<CopyLink> DryRunLinks=new List<CopyLink>();
        public long CapturedCallbacks, AppliedCallbacks;
    }
    internal sealed class OrderSnapshot
    {
        public Order Source;
        public Account Origin;
        public string InstrumentName;
        public int Session, Execution, Filled, LeaderPosition;
        public string Id, Oco, Name;
        public OrderState State;
        public OrderAction Action;
        public OrderType Type;
        public OrderEntry Entry;
        public TimeInForce Tif;
        public DateTime Gtd;
        public int Quantity;
        public double Limit, Stop;
        // NinjaTrader's Order Ticket / Chart Trader send Sell to OPEN a short and Buy to COVER one, so the action alone cannot say entry vs exit.
        // LeaderOrderLedger pins intent at first observation.
        public bool? ExitResolved;
        public bool Exit { get { return ExitResolved.HasValue ? ExitResolved.Value : (Action==OrderAction.Sell || Action==OrderAction.BuyToCover); } }
    }
    internal sealed class CopyLink
    {
        public EngineAccount Follower;
        public Order Order;
        public OrderSnapshot Latest;
        public bool Exit, Waiting;
        public volatile bool Cancelled;
        // Set ONLY when the ENGINE retired this exit because its OCO group completed (never when the leader cancelled it).
        // A retired sibling no longer reserves exit capacity for a DIFFERENT OCO group; a leader-cancelled order that the provider
        // has not acknowledged is still a working order and keeps reserving.
        public bool OcoRetired, OwnershipUncertain, FlatRetired;
        public DateTime WaitingSince=DateTime.UtcNow;
        public string Oco, ProviderId;
        // True while ProviderId is only the client-side id NinjaTrader assigns before submission (event state Initialized). It may be replaced ONCE by the exchange id.
        public bool ProviderIdPreSubmit;
        public int Desired, ObservedFilled, RequestedQuantity, ReservedQuantity;
        public int EntrySequence;
        public long TradeCycleId;
        public volatile CommandState CancelState;
        // Submit and Cancel share the account dispatcher. A local veto never reaches this point.
        public volatile bool HandedToProvider;
        public DesiredOrderSpec DesiredSpec, SubmittedSpec;
        public ExitGroup Group;
        public OrderAction SubmittedAction;
        public OrderState ObservedState;
        public bool CancellationRequested, SubmissionInFlight, AcceptanceConfirmed;
        // Change commands dispatched but not yet returned from the provider, and the values the LAST one requested. While any is in flight the
        // "nothing to change" comparison must use these, not the order's applied values, or a revert to the old price is silently dropped.
        public int ChangesInFlight;
        public readonly List<int> PendingChangeQuantities=new List<int>();
        public double SentLimit, SentStop; public int SentQty;
        // Set when a Change is handed to the provider; cleared only by the provider's answer (Accepted / Working / TriggerPending / PartFilled or terminal).
        // Real NT (Tradovate): Account.Change returns at once and raises ChangePending with the OLD price; the new price arrives ~1 s later.
        // Comparing against the order's own price in that window re-sent Change on every callback (140-350 Changes per account for 2 leader moves).
        public bool AwaitingChangeAck;
        public readonly HashSet<Order> Wrappers=new HashSet<Order>();
        public readonly List<FollowerSnapshot> ExecutionEvidence=new List<FollowerSnapshot>();
    }
    // A claim is a fixed ordinal interval of ONE copied entry's cumulative captured fills.
    // It is an allocation chosen by this copier, not a broker/ATM parent-child assertion.
    internal sealed class EntryLotClaim
    {
        public readonly CopyLink Entry;
        public readonly int First, Count;
        public EntryLotClaim(CopyLink entry,int first,int count){Entry=entry;First=first;Count=count;}
        public int Captured {get{return Math.Max(0,Math.Min(Count,Entry.ObservedFilled-First));}}
    }
    internal sealed class ExitGroup
    {
        public readonly string Id;
        public readonly int Session;
        public long TradeCycleId;
        public readonly List<EntryLotClaim> Claims=new List<EntryLotClaim>();
        public readonly List<CopyLink> Members=new List<CopyLink>();
        public decimal Demand;
        public int LeaderDemand, Quota, PlannedQuota, Revision, PendingRetirements;
        public bool Completed, Frozen, FlatRetired;
        public ExitGroup(string id,int session){Id=id;Session=session;}
    }
    internal sealed class GroupSupportCertificate
    {
        public readonly string GroupId;
        public readonly int Session, Revision, Quota, EntryFilled, ExitFilled, Held, Future;
        public readonly long Frontier, LeaderFrontier;
        public readonly bool Supported, Complete, Settled, ClosedByMarket;
        public GroupSupportCertificate(string groupId,int session,int revision,int quota,int entryFilled,int exitFilled,long frontier,long leaderFrontier,bool supported,bool settled,bool retired,bool closedByMarket)
        {
            GroupId=groupId;
            Session=session;Revision=revision;Quota=quota;EntryFilled=entryFilled;ExitFilled=exitFilled;Frontier=frontier;LeaderFrontier=leaderFrontier;
            Held=retired?0:Math.Max(0,entryFilled-exitFilled);Future=retired?0:Math.Max(0,quota-entryFilled);
            Supported=supported;Settled=settled;Complete=supported&&settled&&quota>0&&entryFilled==quota&&exitFilled==quota;
            ClosedByMarket=closedByMarket;
        }
    }
    internal sealed class ProtectionPlan
    {
        public readonly int Session, Owned, Covered, Unprotected;
        public readonly long LeaderFrontier, FollowerFrontier;
        public readonly GroupSupportCertificate[] Groups;
        public ProtectionPlan(int session,long leader,long follower,int owned,int covered,GroupSupportCertificate[] groups)
        {Session=session;LeaderFrontier=leader;FollowerFrontier=follower;Owned=owned;Covered=covered;Unprotected=Math.Max(0,owned-covered);Groups=groups;}
    }
    // This refusal occurs before a provider call; it must not masquerade as unknown acceptance.
    internal sealed class GroupSupportChangedException : InvalidOperationException
    {
        public GroupSupportChangedException(string message):base(message){}
    }
    internal sealed class FollowerSnapshot
    {
        public readonly Account Account;
        public readonly Order Wrapper;
        public readonly string InstrumentName, ProviderId;
        public readonly OrderAction Action;
        public readonly OrderType Type;
        public readonly OrderState State;
        public readonly int Filled, Quantity, Session, WrapperQuantity, WrapperQuantityChanged;
        public readonly double Limit, Stop;
        public FollowerSnapshot(Account account,OrderEventArgs e,int session)
        {
            Account=account; Wrapper=e.Order; Session=session; State=e.OrderState; Quantity=e.Quantity; Limit=e.LimitPrice; Stop=e.StopPrice;
            InstrumentName=Wrapper.Instrument==null?null:Wrapper.Instrument.FullName; ProviderId=e.OrderId;
            // Event payload is execution evidence; wrapper supplies only metadata absent from OrderEventArgs.
            Filled=e.Filled; Action=Wrapper.OrderAction; Type=Wrapper.OrderType;
            // Contradiction hints only: neither wrapper value acknowledges acceptance or adds owned fills.
            WrapperQuantity=Wrapper.Quantity;WrapperQuantityChanged=Wrapper.QuantityChanged;
        }
    }
    // All broker API calls are on one serial worker OUTSIDE queue/collection locks.
    // Account callbacks capture data only; no WPF reads, no Account API under a lock.
    internal sealed class CopierEngine : IDisposable
    {
        readonly SerialWorker worker;
        readonly Action<string> log;
        readonly Action<AccountTelemetry> telemetry;
        readonly Action<bool,string> stateChanged;
        readonly Action<string,string> durableLock;
        Account[] sessionAccounts=new Account[0];
        readonly Dictionary<string,List<CopyLink>> links=new Dictionary<string,List<CopyLink>>();
        OcoMap oco=new OcoMap();
        LeaderOrderLedger leaderLedger=new LeaderOrderLedger();
        readonly FlattenCoordinator flatten=new FlattenCoordinator();
        ReconciliationItem lastFlatten;
        volatile SessionSnapshot snapshot=new SessionSnapshot();
        public SessionSnapshot Snapshot {get{return snapshot;}}
        public Action<CopierEvent> EventSink;
        object leaderConnection;
        string leaderKey;
        void Emit(string code,string level,string category,string account,string message,string requestId=null)
        {
            var sink=EventSink;
            if(sink==null){log(message);return;}
            sink(new CopierEvent{EventCode=code,Severity=level,Category=category,AccountKey=account,
                Instrument=instrument==null?"":instrument.FullName,RequestId=requestId,Message=message});
        }
        void UpdateSnapshot()
        {
            var rows=followers.Where(f=>f.Latest!=null).Select(f=>f.Latest).ToArray();
            var issues=rows.Where(t=>t.Locked||!string.IsNullOrEmpty(t.Reason)||t.Unprotected>0)
                .Select(t=>t.Name+": "+(string.IsNullOrEmpty(t.Reason)?"Unprotected lots: "+t.Unprotected:t.Reason)).ToList();
            var pending=flatten.Pending.Select(r=>r.Item.Copy()).ToArray();
            issues.AddRange(pending.Select(i=>i.AccountKey+": "+i.Reason));
            bool fault=pending.Any(i=>i.State==FlattenState.AcceptanceUnknown||i.State==FlattenState.ManualReconciliation);
            snapshot=new SessionSnapshot{Generation=SessionGeneration,Attached=attached,CanResume=CanResume,DryRun=attached&&DryRun,
                State=fault?SessionState.Error:!attached?SessionState.Stopped:entries?SessionState.Copying:pauseOnly?SessionState.Paused:SessionState.Error,
                Followers=rows,Reconciliation=pending,LastFlatten=lastFlatten==null?null:lastFlatten.Copy(),Issues=issues.ToArray(),FollowerPnl=rows.Sum(t=>t.Pnl),
                Active=rows.Count(t=>entries&&t.Following&&!t.Paused&&!t.Locked&&!t.Flattening),
                Locked=rows.Count(t=>t.Locked),Paused=rows.Count(t=>!t.Locked&&t.Following&&(t.Paused||pauseOnly)),
                Unprotected=rows.Count(t=>t.Unprotected>0)};
        }
        readonly Dictionary<Order,string> identities=new Dictionary<Order,string>();
        readonly Dictionary<Account,Dictionary<string,string>> providerIdentities=new Dictionary<Account,Dictionary<string,string>>();
        readonly Dictionary<Order,string> wrapperProviderIds=new Dictionary<Order,string>();
        // Wrappers whose recorded provider id is still the pre-submit client id (first seen in state Initialized). Real NT (Tradovate, 2026-10-15):
        // that id is replaced by the exchange id exactly once when the order is submitted; the first replacement is the same order, any later change is not.
        readonly HashSet<Order> preSubmitProviderIds=new HashSet<Order>();
        readonly object identityGate=new object();
        readonly List<EngineAccount> followers=new List<EngineAccount>();
        volatile EngineAccount[] followerView=new EngineAccount[0];
        readonly HashSet<string> tombstones=new HashSet<string>();
        readonly HashSet<EngineAccount> persistenceFailed=new HashSet<EngineAccount>();
        EventHandler<OrderEventArgs> leaderHandler, followerHandler;
        Account leader;
        Instrument instrument;
        volatile bool entries, attached, disposed, ledgerUnresolved;
        // True only while entries are off because of GuardedPause (user button or trading-day boundary). Every other way entries go off
        // (engine error, leader disconnect, invalid / ambiguous leader order, history bound, persistence failure, flatten) clears it, so
        // ResumeEntries can never undo a safety block; those still need Stop flat + Start.
        volatile bool pauseOnly;
        int pollPending, controlGeneration, sessionGeneration;
        long leaderCaptured, leaderApplied;
        int pendingFollowerCallbacks, nextEntrySequence;
        int providerCallsInFlight;
        readonly List<SerialWorker> dispatchers=new List<SerialWorker>();
        internal int ProviderCallsInFlight { get { return Volatile.Read(ref providerCallsInFlight); } }
        readonly object controlGate=new object();
        readonly object admissionGate=new object();
        bool mirrorAtm=true;
        const string LateEntryReason="Late uncovered entry fill after exit completion — manual recovery required; coverage not established";
        public bool Attached { get { return attached; } }
        volatile ExecutionMode executionMode=ExecutionMode.Standard;
        public bool DryRun {get{return executionMode.DryRun;}}
        public ExecutionMode Mode {get{return executionMode;}}
        public bool EntriesArmed { get { return entries; } }
        public int SessionGeneration {get{return Volatile.Read(ref sessionGeneration);}}
        public CopierEngine(Action<string> logger,Action<AccountTelemetry> onTelemetry,Action<bool,string> onState,Action<string,string> persistLatch)
        {
            log=logger; telemetry=onTelemetry; stateChanged=onState;durableLock=persistLatch;
            worker=new SerialWorker(ex=>{ entries=false;pauseOnly=false; log("ENGINE ERROR: "+LogExport.Detail(ex)+" — entries blocked; coverage unverified, manual recovery required"); stateChanged(attached,"Error — guarded pause; verify exposure manually"); });
            worker.AfterWork=UpdateSnapshot;
        }
        public static bool Listable(Account a){return a!=null&&Connected(a);}
        static bool Connected(Account a) { return a.Connection!=null && a.Connection.Status==ConnectionStatus.Connected; }
        public static int Position(Account a,Instrument inst)
        {
            lock(a.Positions) { var p=a.Positions.FirstOrDefault(x=>x.Instrument.FullName==inst.FullName); return p==null ? 0 : p.Quantity*(p.MarketPosition==MarketPosition.Long?1:p.MarketPosition==MarketPosition.Short?-1:0); }
        }
        // Names every account that blocks Start and why, so the user can flatten / cancel the right one instead of guessing.
        public static string DirtyReport(IEnumerable<Account> accounts,Instrument inst)
        {
            var parts=new List<string>();
            foreach(var a in accounts)
            {
                if(Clean(a,inst))continue;
                int p=Position(a,inst); string w="";
                lock(a.Orders){var open=a.Orders.Where(o=>BlocksStart(o,inst)).ToArray();if(open.Length>0)w=open.Length+" open order(s) ["+string.Join(",",open.Select(o=>o.OrderAction+" "+o.OrderState))+"]";}
                parts.Add(a.Name+": "+(p!=0?"position "+p.ToString("+0;-0"):"")+(p!=0&&w.Length>0?", ":"")+w);
            }
            return "Blocked by "+string.Join("; ",parts)+".";
        }
        // A COPIER order (Name "KTC>...") still in state Initialized was created but never sent (left behind by a dry run or a failed submit). It is not on the market and cannot fill,
        // so it must not block a new session. Any other Initialized order (manual / another tool) still blocks: it may be about to submit.
        static bool BlocksStart(Order o,Instrument inst){return o.Instrument!=null&&o.Instrument.FullName==inst.FullName&&!Order.IsTerminalState(o.OrderState)&&!(o.OrderState==OrderState.Initialized&&o.Filled==0&&o.Name!=null&&o.Name.StartsWith("KTC>",StringComparison.Ordinal));}
        public static bool Clean(Account a,Instrument inst)
        {
            if(Position(a,inst)!=0)return false;
            lock(a.Orders) return !a.Orders.Any(o=>BlocksStart(o,inst));
        }
        public void Start(Account selected,Instrument inst,IEnumerable<Tuple<Account,RiskSettings,RiskLatch>> selectedFollowers,bool copyAtm=true)
        {Start(selected,inst,selectedFollowers,ExecutionMode.Standard,copyAtm);}
        public void Start(Account selected,Instrument inst,IEnumerable<Tuple<Account,RiskSettings,RiskLatch>> selectedFollowers,ExecutionMode mode,bool copyAtm=true)
        {
            var scope=selectedFollowers==null?null:selectedFollowers.ToArray();
            if(mode==null||!Listable(selected)||inst==null||string.IsNullOrWhiteSpace(inst.FullName)||scope==null||scope.Length==0||
                scope.Any(x=>x==null||!Listable(x.Item1)||x.Item2==null||x.Item3==null))
            {log("Start refused: select a connected leader, instrument and followers.");return;}
            var identitiesAtRequest=scope.Select(x=>x.Item1).Concat(new[]{selected}).Select(a=>new {Account=a,a.Name,a.Connection}).ToArray();
            string contract=inst.FullName;
            selectedFollowers=scope;
            var list=selectedFollowers.Select(x=>Tuple.Create(x.Item1,x.Item2.Clone(),new RiskLatch{Locked=x.Item3.Locked,Reason=x.Item3.Reason})).ToArray();
            int request=Volatile.Read(ref controlGeneration);
            worker.Post(()=>
            {
                if(disposed || request!=Volatile.Read(ref controlGeneration))return;
                if(attached) { log("Already managing a session. Stop while flat first."); return; }
                if(flatten.Pending.Any()||inst.FullName!=contract||identitiesAtRequest.Any(x=>string.IsNullOrWhiteSpace(x.Name)||
                    x.Account.Name!=x.Name||x.Connection!=x.Account.Connection||!Listable(x.Account)))
                {log("Start refused: pending flatten or account connection changed.");return;}
                if(list.Length==0 || list.Select(x=>x.Item1.Name).Distinct().Count()!=list.Length || list.Any(x=>x.Item1==selected || x.Item1.Name==selected.Name || !x.Item2.Valid() || x.Item3.Locked)) { log("Start refused: select unlocked, valid followers."); return; }
                var accounts=list.Select(x=>x.Item1).Concat(new[]{selected}).Distinct().ToArray();
                if(accounts.Any(a=>!Connected(a))) { log("Start refused: all selected accounts must be connected."); return; }
                if(!SessionOwnership.Acquire(accounts.Select(a=>"account:"+a.Name),this)) { log("Start refused: another copier window owns one of these accounts."); return; }
                try
                {
                    if(accounts.Any(a=>!Clean(a,inst))) throw new InvalidOperationException("Selected instrument already has a position / working order. No adoption or catch-up. "+DirtyReport(accounts,inst));
                    Interlocked.Increment(ref sessionGeneration);
                    executionMode=mode;oco=new OcoMap();leaderLedger=new LeaderOrderLedger();
                    leaderConnection=selected.Connection;leaderKey=selected.Name;
                    leader=selected; instrument=inst;mirrorAtm=copyAtm;sessionAccounts=accounts; DisposeDispatchers(); followers.Clear(); links.Clear(); tombstones.Clear();
                    lock(identityGate) { identities.Clear(); providerIdentities.Clear(); wrapperProviderIds.Clear(); preSubmitProviderIds.Clear(); }
                    foreach(var item in list) followers.Add(new EngineAccount { Dispatcher=NewDispatcher(),Account=item.Item1,AccountKey=item.Item1.Name,Connection=item.Item1.Connection,Settings=item.Item2.Clone(),Latch=new RiskLatch {Locked=item.Item3.Locked,Reason=item.Item3.Reason},HighWater=item.Item2.HighWater });
                    foreach(var f in followers){ Order[] existing; lock(f.Account.Orders)existing=f.Account.Orders.ToArray(); foreach(var o in existing){ if(o==null||o.Instrument==null||o.Instrument.FullName!=inst.FullName)continue; if(Order.IsTerminalState(o.OrderState))f.AddHistory(o); else if(o.OrderState==OrderState.Initialized&&o.Name!=null&&o.Name.StartsWith("KTC>",StringComparison.Ordinal))f.PreSessionGhost.Add(o); } }
                    foreach(var f in followers.Where(x=>!x.Settings.CopyAtm||!copyAtm))log(f.Account.Name+": ATM exit mirroring OFF — nonmarket exits skipped; market closes only. No native ATM clone / autonomous protection.");
                    followerView=followers.ToArray();
                    attached=true; entries=false;pauseOnly=false;
                    int session=sessionGeneration; Account origin=leader; string instrumentName=instrument.FullName;
                    leaderHandler=(sender,args)=>LeaderUpdate(sender,args,session,origin,instrumentName);
                    followerHandler=(sender,args)=>FollowerUpdate(sender,args,session,instrumentName);
                    leader.OrderUpdate+=leaderHandler;
                    foreach(var f in followers) f.Account.OrderUpdate+=followerHandler;
                    // Recheck after subscribing. External manual activity during arming is fail-closed.
                    if(accounts.Any(a=>!Clean(a,inst))) throw new InvalidOperationException("Activity detected while arming. Start again only when flat.");
                    foreach(var f in followers) CheckRisk(f);
                    if(followers.Any(f=>f.Latch.Locked)) throw new InvalidOperationException("Risk guard latched at start; review telemetry/baseline.");
                    lock(controlGate) { if(request!=controlGeneration)throw new InvalidOperationException("Start superseded by guard"); entries=true; } stateChanged(true,"COPYING — "+leader.Name+" / "+instrument.FullName); foreach(var f in followers)Publish(f);log("Armed explicitly: "+followers.Count+" follower(s).");
                }
                catch(Exception ex) { Detach(); log("Start refused: "+LogExport.Detail(ex)); }
            });
        }
        string Identity(Order order,string providerId,OrderState state)
        {
            lock(identityGate)
            {
                string id, prior; string provider=providerId??"";
                Dictionary<string,string> accountIds;
                if(!providerIdentities.TryGetValue(order.Account,out accountIds))providerIdentities[order.Account]=accountIds=new Dictionary<string,string>(StringComparer.Ordinal);
                if(identities.TryGetValue(order,out id))
                {
                    bool preSubmitReplacement=preSubmitProviderIds.Contains(order)&&state!=OrderState.Initialized&&!string.IsNullOrEmpty(provider);
                    if(wrapperProviderIds.TryGetValue(order,out prior)&&!string.IsNullOrEmpty(prior)&&provider!=prior&&!preSubmitReplacement)return null;
                    if(!string.IsNullOrEmpty(provider))
                    {
                        string mapped; if(accountIds.TryGetValue(provider,out mapped)&&mapped!=id)return null;
                        accountIds[provider]=id; wrapperProviderIds[order]=provider;
                        if(state!=OrderState.Initialized)preSubmitProviderIds.Remove(order);
                    }
                    return id;
                }
                if(!string.IsNullOrEmpty(provider)&&accountIds.TryGetValue(provider,out id)) { identities[order]=id; wrapperProviderIds[order]=provider;return id; }
                // Blank IDs can only start at the initial state; a later unknown wrapper is ambiguous.
                if(string.IsNullOrEmpty(provider)&&state!=OrderState.Submitted)return null;
                id=Guid.NewGuid().ToString("N"); identities[order]=id;
                if(!string.IsNullOrEmpty(provider)){accountIds[provider]=id;wrapperProviderIds[order]=provider;if(state==OrderState.Initialized)preSubmitProviderIds.Add(order);}
                return id;
            }
        }
        void LeaderUpdate(object sender,OrderEventArgs e,int generation,Account subscribedLeader,string subscribedInstrument)
        {
            if(generation!=Volatile.Read(ref sessionGeneration)||subscribedLeader!=leader)return;
            int execution=Volatile.Read(ref controlGeneration);
            Account origin=sender as Account; Instrument selectedInstrument=instrument;
            Order order=e.Order;
            if(origin!=leader || order==null || order.Account!=origin || selectedInstrument==null)return;
            if(disposed || !attached || order==null || order.Instrument==null || order.Instrument.FullName!=subscribedInstrument || (order.Name ?? "").StartsWith("KTC>"))return;
            var s=new OrderSnapshot {Source=order,Origin=origin,InstrumentName=selectedInstrument.FullName,Session=generation,Execution=execution,Filled=e.Filled,LeaderPosition=Position(origin,selectedInstrument),Id=Identity(order,e.OrderId,e.OrderState),Oco=order.Oco,Name=order.Name,State=e.OrderState,Action=order.OrderAction,Type=order.OrderType,Entry=order.OrderEntry,Tif=order.TimeInForce,Gtd=order.Gtd,Quantity=e.Quantity,Limit=e.LimitPrice,Stop=e.StopPrice};
            lock(controlGate)Interlocked.Increment(ref leaderCaptured);
            if(!worker.Post(()=>{try{Process(s);}finally{Interlocked.Increment(ref leaderApplied);foreach(var f in followers)MaintainProtection(f);}}))
                Interlocked.Increment(ref leaderApplied);
        }
        static bool Alive(OrderState s) { return s==OrderState.Submitted || s==OrderState.Accepted || s==OrderState.Working || s==OrderState.TriggerPending || s==OrderState.PartFilled; }
        void Process(OrderSnapshot s)
        {
            if(!attached||s.Origin!=leader||s.Source.Account!=leader||s.Session!=Volatile.Read(ref sessionGeneration)||s.InstrumentName!=instrument.FullName)return;
            if(s.Id==null) { BlockEntries();foreach(var f in followers){f.AllocationUncertain=true;Lock(f,"Ambiguous provider order identity / transition — no catch-up, manual recovery required");}return; }
            if(!leaderLedger.Observe(s))return;
            if(!links.ContainsKey(s.Id)&&(!s.Exit&&s.Execution!=Volatile.Read(ref controlGeneration)||Order.IsTerminalState(s.State)))
            {tombstones.Add(s.Id);return;}
            // Session-frozen mode. Market closes still mirror when bracket copying is off.
            if(s.Exit&&s.Type!=OrderType.Market&&!mirrorAtm)return;
            if(!RiskPolicy.Finite(s.Limit)||!RiskPolicy.Finite(s.Stop)||s.Limit<0||s.Stop<0||s.Quantity<=0||s.Quantity>1000000 ||
                !(s.Action==OrderAction.Buy||s.Action==OrderAction.SellShort||s.Action==OrderAction.Sell||s.Action==OrderAction.BuyToCover) ||
                !(s.Type==OrderType.Market||s.Type==OrderType.Limit||s.Type==OrderType.StopMarket||s.Type==OrderType.StopLimit||s.Type==OrderType.MIT))
            { BlockEntries(); foreach(var f in followers)Lock(f,"Invalid / unsupported leader order — entries blocked"); return; }
            if(!Listable(leader)||leader.Name!=leaderKey||leader.Connection!=leaderConnection)
            {BlockEntries();foreach(var f in followers)Lock(f,"Leader disconnected — no catch-up",!Connected(f.Account),NotifyPrefs.Disconnect);return;}
            List<CopyLink> copies;
            if(!links.TryGetValue(s.Id,out copies))
            {
                if(tombstones.Contains(s.Id) || !Alive(s.State)) return;
                if(!s.Exit&&links.Count+tombstones.Count>=10000) { entries=false;pauseOnly=false; log("Session history bound reached — guarded pause; stop flat and restart."); return; }
                copies=new List<CopyLink>(); links[s.Id]=copies; // register BEFORE any Create/Submit and before reentrant callbacks.
                if(!CopyLedger.AllowNew(entries,s.Exit)) { tombstones.Add(s.Id); return; }
                foreach(var f in followers)
                {
                    try
                    {
                        CheckRisk(f);
                        if(s.Exit&&s.Type!=OrderType.Market&&!f.Settings.CopyAtm)continue;
                        if(f.Flattening || !Connected(f.Account))continue;
                        if(!s.Exit && (!entries || !f.Following || f.Paused || f.Latch.Locked || f.Ignored.Contains(s.Id)))continue;
                        int desired;
                        if(s.Exit)
                        {
                            var exit=ExitQuantity(f,s);
                            if(!exit.HasValue)continue;
                            desired=exit.Value;
                        }
                        else
                        {
                            var plan=DryRun&&f.Settings.SizingMode=="Fixed"
                                ?SizingPolicy.PlanEntry(s.Quantity,f.Settings,PreviewCommittedLots(f))
                                :SizingPolicy.PlanEntry(s.Quantity,f.Settings,Math.Abs(EntryPosition(f)),PendingEntries(f));
                            if(plan.Reason.Length>0)log(f.Account.Name+": "+plan.Reason);
                            desired=plan.Quantity;
                        }
                        // Retain zero-lot Fixed increments for subsequent cumulative rounding.
                        if(desired<=0&&(!s.Exit||string.IsNullOrEmpty(s.Oco)&&f.Settings.SizingMode!="Fixed"))continue;
                        var link=new CopyLink {Follower=f,TradeCycleId=f.TradeCycleId,Latest=s,Exit=s.Exit,Desired=desired,
                            DesiredSpec=new DesiredOrderSpec(desired,s.Limit,s.Stop),Oco=oco.Get(f.Account.Name+"#"+f.TradeCycleId,s.Oco),Waiting=true};
                        link.EntrySequence=++nextEntrySequence;copies.Add(link);
                        if(DryRun&&f.Settings.SizingMode=="Fixed")f.DryRunLinks.Add(link);
                        if(!DryRun||f.Settings.SizingMode=="Fixed")RegisterGroup(link);
                        Submit(link);
                    }
                    catch(Exception ex) { Lock(f,"Order error: "+LogExport.Detail(ex)); }
                }
            }
            else foreach(CopyLink link in copies)
            {
                try
                {
                    if(link.Cancelled||link.TradeCycleId!=link.Follower.TradeCycleId)continue;
                    if(DryRun)
                    {
                        if(s.State==OrderState.Cancelled||s.State==OrderState.Rejected)
                        {link.Cancelled=true;log("DRY RUN would cancel "+link.Follower.AccountKey);}
                        else if(Alive(s.State)&&(link.Latest.Quantity!=s.Quantity||link.Latest.Limit!=s.Limit||link.Latest.Stop!=s.Stop))
                            log("DRY RUN would amend "+link.Follower.AccountKey);
                        bool resized=link.Latest.Quantity!=s.Quantity;
                        link.Latest=s;
                        if(link.Follower.Settings.SizingMode=="Fixed")
                        {
                            if(resized&&link.Exit&&link.Group==null&&Alive(s.State))
                                link.Desired=ExitQuantity(link.Follower,s,link).GetValueOrDefault();
                            if(resized||link.Cancelled||s.Filled>0)AllocateGroupLots(link.Follower);
                            if(s.Exit&&s.Filled>0)FinishPreviewCycleIfFlat(link.Follower);
                        }
                        continue;
                    }
                    if(s.Action!=link.Latest.Action||s.Type!=link.Latest.Type||s.Oco!=link.Latest.Oco||s.Tif!=link.Latest.Tif)
                    { link.OwnershipUncertain=true;if(link.Group!=null)link.Group.Frozen=true;Lock(link.Follower,"Unsupported leader action / type / OCO / time-in-force transition — submitted order unchanged; manual recovery required");continue; }
                    int priorQuantity=link.Latest.Quantity;
                    link.Latest=s;
                    if(s.State==OrderState.Cancelled || s.State==OrderState.Rejected)
                    {
                        link.Cancelled=true; link.Waiting=false;
                        RequestCancel(link,"Leader cancellation unresolved: ");
                        continue;
                    }
                    if(Alive(s.State))
                    {
                        var f=link.Follower;
                        if(link.Exit)
                        {
                            // Repeated states and price edits cannot turn a prior zero-lot
                            // scale-out into a new order after a later scale-in.
                            if(s.Quantity!=priorQuantity)
                            {
                                int before=link.Desired;
                                link.Desired=ExitQuantity(f,s,link).GetValueOrDefault();
                                if(before==0&&link.Desired>0&&link.Order==null)link.Waiting=true;
                            }
                        }
                        else if(s.Quantity!=priorQuantity)
                        {
                            var plan=SizingPolicy.PlanEntry(s.Quantity,f.Settings,Math.Max(0,Math.Abs(OwnedPosition(f))-link.ObservedFilled),PendingEntries(f,link.Order));
                            if(plan.Reason.Length>0)log(f.Account.Name+": "+plan.Reason);
                            if(plan.Quantity>0||plan.Reason=="Ratio rounds to 0 lots")link.Desired=plan.Quantity;
                        }
                        link.DesiredSpec=new DesiredOrderSpec(link.Desired,s.Limit,s.Stop);
                        if(link.Group!=null)RefreshGroupPlan(link.Group);
                        if(link.Waiting){if(!link.Follower.Flattening)Submit(link);} else Change(link);
                    }
                }
                catch(Exception ex) { Lock(link.Follower,"Manage error: "+LogExport.Detail(ex)); }
            }
            // A retired OCO member can still advance the leader ledger. Refresh even
            // when its own copy ignored this callback. MaintainProtection submits only
            // after the leader callback has been applied and rechecks exit capacity.
            if(s.Exit&&(s.Filled>0||Order.IsTerminalState(s.State)))
            {
                foreach(var link in links.Values.SelectMany(v=>v).Where(x=>x.Exit&&x.Group==null&&x.Order==null&&
                    !x.Cancelled&&!x.FlatRetired&&(x.Waiting||x.Desired==0)&&Alive(x.Latest.State)&&
                    x.TradeCycleId==x.Follower.TradeCycleId&&!x.Follower.ExitCompleted&&x.Follower.Settings.SizingMode=="Fixed")
                    .OrderBy(x=>x.EntrySequence))
                {
                    link.Desired=ExitQuantity(link.Follower,link.Latest,link,refresh:true).GetValueOrDefault();
                    link.DesiredSpec=new DesiredOrderSpec(link.Desired,link.Latest.Limit,link.Latest.Stop);
                    link.Waiting=link.Desired>0;
                    if(DryRun&&link.Waiting)Submit(link);
                }
            }
        }
        // A preview has no provider callbacks. In live mode the same proportion
        // can reserve pending lots for sizing, never establish a follower fill.
        int ProportionalFill(CopyLink x)
        {
            int filled=Math.Min(x.Latest.Quantity,leaderLedger.Filled(x.Latest.Id));
            int quantity=DryRun?x.Desired:x.RequestedQuantity;
            return (int)SizingPolicy.Round((decimal)quantity*filled/x.Latest.Quantity,x.Follower.Settings.RoundingMode);
        }
        int PreviewCommittedLots(EngineAccount f)
        {
            return Math.Max(0,f.DryRunLinks.Sum(x=>x.Exit?-ProportionalFill(x):x.Cancelled?ProportionalFill(x):x.Desired));
        }
        void FinishPreviewCycleIfFlat(EngineAccount f)
        {
            long opened=f.DryRunLinks.Where(x=>!x.Exit).Sum(x=>(long)(x.Cancelled?leaderLedger.Filled(x.Latest.Id):x.Latest.Quantity));
            long closed=f.DryRunLinks.Where(x=>x.Exit).Sum(x=>(long)leaderLedger.Filled(x.Latest.Id));
            if(opened==0||closed!=opened)return;
            f.DryRunLinks.Clear();f.ExitGroups.Clear();f.TradeCycleId++;Publish(f);
        }
        IEnumerable<CopyLink> CycleLinks(EngineAccount f)
        {
            if(DryRun)return f.DryRunLinks;
            return links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x.TradeCycleId==f.TradeCycleId&&!x.FlatRetired);
        }
        // Match the side of the copied entry, including ticket-style Sell to open a short.
        IEnumerable<CopyLink> CycleEntries(EngineAccount f,bool exitLong)
        {
            return CycleLinks(f).Where(x=>{
                var action=DryRun?x.Latest.Action:x.SubmittedAction;
                return !x.Exit&&(DryRun||x.Order!=null)&&(exitLong?action==OrderAction.Buy:
                    action==OrderAction.SellShort||action==OrderAction.Sell);
            });
        }
        static int EntryCapacity(CopyLink entry)
        {
            // A terminal order contributes only its captured fills. A working order's total
            // already includes its partial fills. Never add the filled prefix a second time.
            return Order.IsTerminalState(entry.ObservedState)?entry.ObservedFilled:Math.Max(entry.ObservedFilled,entry.RequestedQuantity);
        }
        struct ExitScale
        {
            public long LeaderLots,FollowerLots;
            public decimal Scale(long quantity)
            {
                return LeaderLots==0?0:Math.Min(int.MaxValue,(decimal)quantity*FollowerLots/LeaderLots);
            }
        }
        ExitScale FixedScale(IEnumerable<CopyLink> entries)
        {
            var scale=new ExitScale();
            foreach(var entry in entries)
            {
                int capacity=DryRun?(entry.Cancelled?ProportionalFill(entry):entry.Desired):EntryCapacity(entry);
                if(capacity==0)continue;
                var s=entry.Latest;
                scale.LeaderLots+=s.State==OrderState.Cancelled||s.State==OrderState.Rejected?s.Filled:s.Quantity;
                scale.FollowerLots+=capacity;
            }
            return scale;
        }
        static decimal ScaledGroupQuantity(EngineAccount f,ExitScale scale,int quantity)
        {
            if(f.Settings.SizingMode=="Fixed")return scale.Scale(quantity);
            return Math.Min(int.MaxValue,SizingPolicy.Scale(quantity,f.Settings.Ratio));
        }
        // The two callbacks can arrive in either order. Count the larger proven
        // prefix once, without inventing a leader execution in the intent ledger.
        int AccountedLeaderExitLots(CopyLink x,ExitScale scale)
        {
            int lf=leaderLedger.Filled(x.Latest.Id);
            if(x.ObservedFilled<=0)return lf;
            if(x.ObservedState==OrderState.Filled||x.RequestedQuantity>0&&x.ObservedFilled>=x.RequestedQuantity)
                return Math.Max(lf,x.Latest.Quantity);
            if(scale.FollowerLots==0)return lf;
            decimal implied=decimal.Ceiling((decimal)x.ObservedFilled*scale.LeaderLots/scale.FollowerLots);
            return Math.Max(lf,(int)Math.Min(x.Latest.Quantity,implied));
        }
        int AccountedFollowerExitLots(CopyLink x)
        {
            if(DryRun)return ProportionalFill(x);
            int pending=CapturedRemaining(x);
            if(pending==0)return x.ObservedFilled;
            // A leader-first fill can still execute against this reservation.
            // Never subtract a pending fill twice, or after its terminal ACK.
            return Math.Max(x.ObservedFilled,Math.Min(x.ObservedFilled+pending,ProportionalFill(x)));
        }
        // A rounded zero still contributes to the next exit. Null has no matching
        // entry and must never acquire a claim on a later trade.
        int? ExitQuantity(EngineAccount f,OrderSnapshot s,CopyLink current=null,bool refresh=false)
        {
            bool exitLong=s.Action==OrderAction.Sell;
            if(f.Settings.SizingMode!="Fixed")
            {
                // An unmatched OCO would otherwise acquire FIFO claims on a later, unrelated entry.
                if(!DryRun&&current==null&&!string.IsNullOrEmpty(s.Oco)&&!CycleEntries(f,exitLong).Any(x=>EntryCapacity(x)>0))return null;
                return (int)SizingPolicy.Round(Math.Min(int.MaxValue,SizingPolicy.Scale(s.Quantity,f.Settings.Ratio)),f.Settings.RoundingMode);
            }
            // Re-evaluation of an earlier zero must not adopt a later scale-in.
            var entries=CycleEntries(f,exitLong);
            if(refresh&&current!=null)entries=entries.Where(x=>x.EntrySequence<current.EntrySequence);
            var scale=FixedScale(entries);
            if(scale.LeaderLots==0||scale.FollowerLots==0)return null;
            // An OCO's alternatives share a quota in AllocateGroupLots. For independent
            // exits round the cumulative leader quantity once, then deduct prior allocations.
            long prior=0,allocated=0;
            if(string.IsNullOrEmpty(s.Oco))
            {
                foreach(var x in CycleLinks(f).Where(x=>x.Exit&&(x.Latest.Action==OrderAction.Sell)==exitLong&&
                    (current==null||x.EntrySequence<current.EntrySequence)))
                {
                    // Working protection is not an earlier market scale-out. Only executed
                    // lots from alternative exits count towards the market-close prefix.
                    if(x.Group!=null||s.Type==OrderType.Market&&x.Latest.Type!=OrderType.Market||
                        x.Latest.State==OrderState.Cancelled||x.Latest.State==OrderState.Rejected)
                    {
                        prior+=AccountedLeaderExitLots(x,scale);
                        allocated+=AccountedFollowerExitLots(x);
                    }
                    else if(!x.Cancelled||x.ObservedState==OrderState.Filled)
                    {
                        prior+=x.Latest.Quantity;
                        allocated+=x.Order==null?x.Desired:(long)x.ObservedFilled+CapturedRemaining(x);
                    }
                }
            }
            decimal target=SizingPolicy.Round(scale.Scale(prior+s.Quantity),f.Settings.RoundingMode);
            if(DryRun)target=Math.Min(target,scale.FollowerLots);
            return (int)Math.Max(0,target-allocated);
        }
        void RegisterGroup(CopyLink link)
        {
            if(!link.Exit||string.IsNullOrEmpty(link.Oco))return;
            var f=link.Follower;ExitGroup group;
            if(!f.ExitGroups.TryGetValue(link.Oco,out group))
            {group=new ExitGroup(link.Oco,Volatile.Read(ref sessionGeneration)){TradeCycleId=f.TradeCycleId};f.ExitGroups.Add(link.Oco,group);}
            link.Group=group;group.Members.Add(link);RefreshGroupPlan(group);
        }
        bool CertifiedWaitingProtection(CopyLink link)
        {
            if(link.Group==null||link.Cancelled||link.Group.Completed||!Alive(link.Latest.State))return false;
            var proof=GroupCertificate(link.Group);
            return proof.Supported&&proof.Held>0;
        }
        static int GroupLeaderQuantity(ExitGroup group)
        {
            // Cancelled intent keeps its allocation until a captured terminal acknowledgement.
            return group.Members.Where(x=>!x.Cancelled||x.Order!=null&&(!Order.IsTerminalState(x.ObservedState)||x.SubmissionInFlight||
                Volatile.Read(ref x.ChangesInFlight)>0||x.RequestedQuantity!=x.ReservedQuantity))
                .Select(x=>x.Latest.Quantity).DefaultIfEmpty(0).Max();
        }
        void RefreshGroupPlan(ExitGroup group)
        {
            if(group.Completed){foreach(var x in group.Members.Where(x=>x.Order==null)){x.Cancelled=true;x.Waiting=false;}return;}
            AllocateGroupLots(group.Members[0].Follower);
        }
        void AllocateGroupLots(EngineAccount f)
        {
            // Only an explicit, captured reduction can release still-unconsumed ordinals.
            // A mutable wrapper, a returned Change, or a pending callback cannot release ownership.
            if(Volatile.Read(ref f.CapturedCallbacks)!=Volatile.Read(ref f.AppliedCallbacks))return;
            var groups=f.ExitGroups.Values.Where(g=>g.TradeCycleId==f.TradeCycleId&&!g.FlatRetired).OrderBy(g=>g.Members[0].EntrySequence);
            foreach(var side in groups.GroupBy(g=>g.Members[0].Latest.Action==OrderAction.Sell))
            {
                var entries=CycleEntries(f,side.Key).OrderBy(x=>x.EntrySequence).ToArray();
                var independent=CycleLinks(f).Where(x=>x.Exit&&x.Group==null&&(x.Latest.Action==OrderAction.Sell)==side.Key).ToArray();
                int consumed=independent.Sum(x=>x.ObservedFilled);
                bool fixedMode=f.Settings.SizingMode=="Fixed";
                var scale=fixedMode?FixedScale(entries):new ExitScale();
                long leaderTotal=fixedMode?independent.Sum(x=>(long)AccountedLeaderExitLots(x,scale)):0;
                // A pending execution affects the rounding prefix only. Ordinal
                // ownership below still consumes exactly the captured follower fills.
                long previous=fixedMode?independent.Sum(x=>(long)AccountedFollowerExitLots(x)):0;
                decimal total=0;
                foreach(var g in side)
                {
                    if(!g.Completed&&!g.Frozen)
                    {
                        int quantity=GroupLeaderQuantity(g);
                        decimal demand=quantity>0?ScaledGroupQuantity(f,scale,quantity):g.Members.Sum(x=>(decimal)x.ObservedFilled);
                        if(g.Demand!=demand||g.LeaderDemand!=quantity){g.Demand=demand;g.LeaderDemand=quantity;g.Revision++;}
                    }
                    // Scale the entire Fixed prefix before dividing (three thirds must
                    // make one lot). A fully cancelled group retains only its spent lots.
                    if(fixedMode&&g.LeaderDemand>0)leaderTotal+=g.LeaderDemand;
                    else total+=g.Demand;
                    // A subsequent scale-in can change the ratio, never the quantity
                    // already consumed by a completed group.
                    if(fixedMode&&g.Completed){previous+=g.Quota;continue;}
                    long whole=checked((long)SizingPolicy.Round(total+scale.Scale(leaderTotal),f.Settings.RoundingMode));
                    g.PlannedQuota=checked((int)Math.Max(0,whole-previous));previous+=g.PlannedQuota;
                }
                if(DryRun)
                {
                    // Use the same cumulative quotas and leg caps, without creating
                    // ownership claims, waiting orders or live coverage.
                    long available=Math.Max(0,scale.FollowerLots-independent.Sum(x=>x.Cancelled?ProportionalFill(x):x.Desired));
                    foreach(var g in side)
                    {
                        g.Quota=(int)Math.Min(available,g.PlannedQuota);available-=g.Quota;
                        foreach(var member in g.Members)member.Desired=GroupMemberQuantity(member,scale);
                    }
                }
                else AllocateGroupLots(side,entries,consumed,scale);
            }
        }
        static int GroupMemberQuantity(CopyLink member,ExitScale scale)
        {
            var g=member.Group;
            int limit=checked((int)decimal.Ceiling(ScaledGroupQuantity(member.Follower,scale,member.Latest.Quantity)));
            // A full-sized leg shares the complete cumulative quota, including
            // rounding carried across a scale-in. Smaller targets keep their cap.
            if(member.Follower.Settings.SizingMode=="Fixed"&&member.Latest.Quantity==g.LeaderDemand)limit=g.PlannedQuota;
            return Math.Min(g.Quota,limit);
        }
        void AllocateGroupLots(IEnumerable<ExitGroup> groups,CopyLink[] entries,int consumedLots,ExitScale scale)
        {
            foreach(var g in groups)
            {
                if(g.Completed||g.Frozen||g.FlatRetired||g.PlannedQuota>=g.Quota)continue;
                int filled=g.Members.Sum(x=>x.ObservedFilled);
                if(filled>g.PlannedQuota||g.Members.Any(x=>x.SubmissionInFlight||Volatile.Read(ref x.ChangesInFlight)>0||x.RequestedQuantity!=x.ReservedQuantity||CapturedRemaining(x)>g.PlannedQuota-filled))continue;
                int keep=g.PlannedQuota;
                var retained=new List<EntryLotClaim>();
                foreach(var claim in g.Claims)
                {
                    int count=Math.Min(keep,claim.Count);if(count>0)retained.Add(new EntryLotClaim(claim.Entry,claim.First,count));keep-=count;
                }
                g.Claims.Clear();g.Claims.AddRange(retained);g.Quota=g.PlannedQuota;g.Revision++;
            }
            foreach(var g in groups)
            {
                if(g.Completed||g.Frozen||g.FlatRetired)continue;
                int remaining=Math.Max(0,g.PlannedQuota-g.Quota);
                var f=g.Members[0].Follower;
                int legacy=consumedLots;
                foreach(var entry in entries)
                {
                    int consumed=Math.Min(legacy,entry.ObservedFilled);legacy-=consumed;
                    // A terminal entry (cancelled / rejected / filled, from captured callbacks) can never fill more: only its observed fills are lots.
                    // Counting its unfilled request let an OCO exit claim a lot of a CANCELLED entry and leave the real fill unprotected (real NT 2026-10-15).
                    int capacity=EntryCapacity(entry);
                    var used=f.ExitGroups.Values.SelectMany(x=>x.Claims).Where(x=>x.Entry==entry).OrderBy(x=>x.First).ToArray();
                    int cursor=consumed;
                    foreach(var claim in used.Concat(new[]{new EntryLotClaim(entry,capacity,0)}))
                    {
                        int count=Math.Min(remaining,Math.Max(0,claim.First-cursor));
                        if(count>0){g.Claims.Add(new EntryLotClaim(entry,cursor,count));g.Quota+=count;remaining-=count;g.Revision++;}
                        cursor=Math.Max(cursor,claim.First+claim.Count);
                        if(remaining==0)break;
                    }
                    if(remaining==0)break;
                }
                foreach(var member in g.Members)
                {
                    member.Desired=GroupMemberQuantity(member,scale);
                    if(member.Order==null&&!member.Cancelled)member.Waiting=member.Desired>0;
                }
            }
        }
        GroupSupportCertificate GroupCertificate(ExitGroup group,bool requireSettledProof=true)
        {
            var f=group.Members[0].Follower;
            int entryFilled=group.Claims.Sum(x=>x.Captured),exitFilled=group.Members.Sum(x=>x.ObservedFilled);
            long frontier=Volatile.Read(ref f.CapturedCallbacks),leaderFrontier=Volatile.Read(ref leaderCaptured);
            bool settled=frontier==Volatile.Read(ref f.AppliedCallbacks)&&leaderFrontier==Volatile.Read(ref leaderApplied)
                &&group.Members.All(x=>!x.SubmissionInFlight&&Volatile.Read(ref x.ChangesInFlight)==0&&x.RequestedQuantity==x.ReservedQuantity);
            bool supported=group.Session==Volatile.Read(ref sessionGeneration)&&!group.FlatRetired&&!group.Frozen&&!f.ProviderFaulted&&!f.AllocationUncertain
                &&frontier==Volatile.Read(ref f.AppliedCallbacks)&&(!requireSettledProof||settled)&&group.Claims.Sum(x=>x.Count)==group.Quota
                &&exitFilled<=entryFilled&&group.Claims.All(x=>!x.Entry.OwnershipUncertain&&x.Entry.Latest.Session==group.Session&&x.Entry.Latest.Id!=null)
                &&group.Members.All(x=>!x.OwnershipUncertain&&x.Latest.Action==group.Members[0].Latest.Action)
                ;
            // Every currently held group lot must still be supported by the captured account-owned net.
            int held=f.ExitGroups.Values.Where(g=>!g.FlatRetired).Sum(g=>Math.Max(0,g.Claims.Sum(x=>x.Captured)-g.Members.Sum(x=>x.ObservedFilled)));
            foreach(var entry in f.ExitGroups.Values.SelectMany(g=>g.Claims).GroupBy(x=>x.Entry))
            {
                int end=0;foreach(var claim in entry.OrderBy(x=>x.First)){if(claim.First<end||claim.First<0||claim.Count<=0)supported=false;end=claim.First+claim.Count;}
            }
            long owned=Math.Abs((long)OwnedPosition(f));
            // A separate market close can consume the whole book without filling either OCO leg.
            // Require its captured fills, no future entries and matching provider position. This
            // authorizes retirement only, never a submission or an invented group execution.
            bool closedByMarket=supported&&settled&&group.TradeCycleId==f.TradeCycleId&&entryFilled==group.Quota&&entryFilled>exitFilled&&
                owned==0&&f.ExitCompleted&&!f.Following&&!f.Flattening&&!f.EvidenceUnresolved&&!HasPendingEntryWork(f)&&
                group.Members.All(x=>!x.AwaitingChangeAck&&(x.Order==null||x.AcceptanceConfirmed||Order.IsTerminalState(x.ObservedState)))&&
                CycleLinks(f).Where(x=>x.Exit&&x.Group==null&&x.Latest.Type==OrderType.Market&&x.ObservedState==OrderState.Filled&&
                    !x.OwnershipUncertain&&ExitSide(x.SubmittedAction)==ExitSide(group.Members[0].Latest.Action)).Sum(x=>(long)x.ObservedFilled)>=held&&
                Position(f.Account,instrument)==0;
            return new GroupSupportCertificate(group.Id,group.Session,group.Revision,group.Quota,entryFilled,exitFilled,frontier,leaderFrontier,supported&&held<=owned,settled,group.FlatRetired,closedByMarket);
        }
        void ReconcileGroups(EngineAccount f)
        {
            AllocateGroupLots(f);
            foreach(var group in f.ExitGroups.Values.ToArray())
            {
                if(group.TradeCycleId!=f.TradeCycleId||group.Completed||group.FlatRetired||group.PendingRetirements!=0)continue;
                var certificate=GroupCertificate(group);
                if(group.Members.Sum(x=>x.ObservedFilled)>group.Claims.Sum(x=>x.Captured))
                {group.Frozen=true;Lock(f,"OCO group fill exceeds captured allocated entry lots — reversal / double fill evidence retained; manual recovery required");continue;}
                if((!certificate.Complete&&!certificate.ClosedByMarket)||f.Flattening||group.Members.Any(x=>x.SubmissionInFlight))continue;
                group.Completed=true;
                foreach(var member in group.Members)
                {
                    member.Cancelled=true;member.Waiting=false;
                    bool wasFlatRetired=member.FlatRetired;
                    if(certificate.ClosedByMarket)member.FlatRetired=true;
                    if(member.Order!=null&&member.CancelState==CommandState.None&&!Order.IsTerminalState(member.ObservedState))
                    {
                        member.OcoRetired=true;group.PendingRetirements++;var order=member.Order;
                        member.CancellationRequested=true;member.CancelState=CommandState.Queued;
                        Dispatch(f,()=>{
                            lock(controlGate)
                            {
                                if(f.ProviderFaulted||f.AllocationUncertain||group.Frozen||certificate.Session!=Volatile.Read(ref sessionGeneration)||certificate.Revision!=Volatile.Read(ref group.Revision)||certificate.Frontier!=Volatile.Read(ref f.CapturedCallbacks)||certificate.LeaderFrontier!=Volatile.Read(ref leaderCaptured))
                                    throw new GroupSupportChangedException("group support frontier changed before cancel authorization; cancellation NOT sent");
                            }
                            // This is a local authorization, never a promise of provider OCO atomicity.
                            member.CancelState=CommandState.Sent;
                            f.Account.Cancel(new[]{order});
                        },err=>{
                            group.PendingRetirements--;
                            if(err is GroupSupportChangedException)
                            {
                                // No Cancel was sent. Retain the order until a NEW settled proof authorizes retirement.
                                member.CancellationRequested=false;member.CancelState=CommandState.None;
                                // Roll back only this attempt. A subsequent ConfirmFlat retires the whole group.
                                if(!group.FlatRetired)member.FlatRetired=wasFlatRetired;
                                group.Completed=false;group.Revision++;member.Cancelled=false;member.OcoRetired=false;
                                log(f.Account.Name+": "+LogExport.Detail(err));
                            }
                            else if(err!=null){member.CancelState=CommandState.AcceptanceUnknown;group.Frozen=true;member.OcoRetired=false;Lock(f,"Certified OCO cancellation unresolved: "+LogExport.Detail(err));}
                        });
                    }
                }
            }
            if(!f.ExitCompleted&&f.ExitGroups.Values.Any(g=>g.TradeCycleId==f.TradeCycleId&&(g.Completed||g.Members.Any(x=>x.ObservedState==OrderState.Filled&&x.ObservedFilled>0)))&&OwnedPosition(f)==0)
            {
                // Stop new entries; account-flat never proves another group's completion.
                // An explicit waiting exit may continue only with its own settled ownership certificate.
                f.ExitCompleted=true;f.Following=false;CancelEntries(f);Publish(f);
                foreach(var waiting in links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x.Exit&&x.Order==null&&x.Group==null)){waiting.Cancelled=true;waiting.Waiting=false;}
            }
        }
        // Lots this copier owns that no non-terminal, non-cancelled exit order of this copier is covering. Never optimistic:
        // an exit still shown Working counts only up to its remaining quantity, so the result can overstate but never understate the gap.
        ProtectionPlan ProtectionPlanFor(EngineAccount f)
        {
            var groups=f.ExitGroups.Values.OrderBy(x=>x.Members[0].EntrySequence).ToArray();
            var certificates=groups.Select(g=>GroupCertificate(g)).ToArray();
            int owned=Math.Abs(OwnedPosition(f)),covered=0;
            for(int i=0;i<groups.Length;i++)
            {
                int actual=groups[i].Members.Where(x=>x.Order!=null&&x.AcceptanceConfirmed&&!x.Cancelled&&!Order.IsTerminalState(x.ObservedState)).Select(CapturedRemaining).DefaultIfEmpty(0).Max();
                covered+=Math.Min(certificates[i].Held,actual);
            }
            int independent=links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x.Exit&&x.Group==null&&x.Order!=null&&x.AcceptanceConfirmed&&!x.Cancelled&&!Order.IsTerminalState(x.ObservedState)).Sum(CapturedRemaining);
            int assigned=certificates.Sum(x=>x.Held);
            covered+=Math.Min(Math.Max(0,owned-assigned),independent);
            return new ProtectionPlan(Volatile.Read(ref sessionGeneration),Volatile.Read(ref leaderCaptured),Volatile.Read(ref f.CapturedCallbacks),owned,Math.Min(owned,covered),certificates);
        }
        int UnprotectedLots(EngineAccount f) {return ProtectionPlanFor(f).Unprotected;}
        string UnprotectedText(EngineAccount f)
        {
            int n=UnprotectedLots(f);
            return n>0?string.Format(CultureInfo.InvariantCulture,n==1?"{0} lot UNPROTECTED (no protective exit working) — check NinjaTrader now and place or flatten by hand; this copier will not create it":"{0} lots UNPROTECTED (no protective exit working) — check NinjaTrader now and place or flatten by hand; this copier will not create it",n):"";
        }
        int OwnedPosition(EngineAccount f)
        {
            long net=0;
            foreach(var x in links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x.Order!=null))
            {
                net+=(x.SubmittedAction==OrderAction.Buy||x.SubmittedAction==OrderAction.BuyToCover?1L:-1L)*x.ObservedFilled;
            }
            net+=f.FlatOffset;
            if(net>int.MaxValue||net<int.MinValue) { Lock(f,"Exposure ledger overflow"); return int.MaxValue; }
            return (int)net;
        }
        CopyLink FindFollowerLink(EngineAccount f,Order wrapper,string provider)
        {
            var all=links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x.Order!=null).ToArray();
            var direct=all.FirstOrDefault(x=>x.Order==wrapper||x.Wrappers.Contains(wrapper));
            if(direct!=null)return direct;
            if(string.IsNullOrEmpty(provider))return null;
            var matches=all.Where(x=>x.ProviderId==provider).ToArray();
            return matches.Length==1?matches[0]:null;
        }
        int EntryPosition(EngineAccount f)
        {
            int p=Position(f.Account,instrument), owned=OwnedPosition(f);
            if(p!=0&&(owned==0||Math.Sign(p)!=Math.Sign(owned)||Math.Abs((long)p)>Math.Abs((long)owned)))
                Lock(f,"Position / owned execution mismatch — no adoption");
            return Math.Abs((long)p)>Math.Abs((long)owned)?p:owned;
        }
        int ExitPosition(EngineAccount f)
        {
            int actual=Position(f.Account,instrument), owned=OwnedPosition(f);
            if(actual==0)return 0; // Position may lag: never manufacture closable exposure.
            if(owned==0||Math.Sign(actual)!=Math.Sign(owned)) { Lock(f,"Unknown / opposite exposure — exit adoption blocked"); return 0; }
            if(Math.Abs((long)actual)>Math.Abs((long)owned))Lock(f,"Unknown excess position — protect owned subset only");
            return Math.Sign(actual)*(int)Math.Min(Math.Abs((long)actual),Math.Abs((long)owned));
        }
        Order[] ExposureOrders(EngineAccount f)
        {
            Order[] actual; lock(f.Account.Orders)actual=f.Account.Orders.ToArray();
            return actual.Select(o=>{var mapped=FindFollowerLink(f,o,o.OrderId);return mapped==null?o:mapped.Order;}).Concat(links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x.Order!=null).Select(x=>x.Order)).Distinct().ToArray();
        }
        int PendingEntries(EngineAccount f,Order excluding=null)
        {
            // Owned capacity is released by captured acknowledgements, never by future wrapper mutation.
            return links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&!x.Exit&&x.Order!=null&&x.Order!=excluding).Sum(CapturedRemaining);
        }
        static int CapturedRemaining(CopyLink link)
        { return Order.IsTerminalState(link.ObservedState)?0:Math.Max(0,link.ReservedQuantity-link.ObservedFilled); }
        // A ticket Buy and an explicit BuyToCover compete for the same short lots.
        static OrderAction ExitSide(OrderAction action){return action==OrderAction.BuyToCover?OrderAction.Buy:action;}
        int ExitReserved(CopyLink current)
        {
            var f=current.Follower;
            // A leader MARKET exit closes everything it can; the copier's OWN working non-market exits (TP / SL) for this account are made obsolete by its fill. Letting them
            // reserve capacity made a market close wait 10 s and lock a protected follower (seen on real NinjaTrader after a per-account Flat of the other follower).
            // Only the copier's own non-market links are ignored here: unknown / manual orders below still reserve, and the market quantity stays bounded by the closable
            // position in AllowedRemaining. Those protective orders are then cancelled by the existing Change path (qty<=filled once the market exit is accepted) and, for OCO
            // members, by the exit-fill path; MarketExitFillCancelsOwnOrphanedStopWithoutOco pins that they are cancelled exactly once.
            bool marketExit=current.Exit&&current.Latest.Type==OrderType.Market;
            var side=ExitSide(current.Latest.Action);
            var reservations=links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x!=current&&x.Exit&&x.Order!=null&&ExitSide(x.SubmittedAction)==side)
                // A Fixed market close can include earlier target fills in its prefix.
                // Keep the outstanding reservation while either execution may be in
                // flight, including a leader fill preceding its follower callback.
                .Where(x=>!marketExit||x.Latest.Type==OrderType.Market||f.Settings.SizingMode=="Fixed"&&
                    (x.ObservedFilled>0||leaderLedger.Filled(x.Latest.Id)>0||current.Order==null&&x.CancellationRequested))
                // Issue #3: a sibling the engine retired because its OCO group completed no longer reserves capacity for ANOTHER group.
                // Its stale captured Working state would otherwise make a still-open group look like it has no closable exposure and
                // get its sole protection cancelled. Leader-cancelled links (Cancelled but not OcoRetired) still reserve until acknowledged.
                // A NEW exit cannot reuse capacity of a leader-cancelled same-OCO member before its terminal ACK.
                // Existing siblings retain their shared reservation: do not resize/cancel sole protection merely because its peer is cancelling.
                .Where(x=>!x.OcoRetired)
                .Select(x=>Tuple.Create(current.Order==null&&x.Cancelled&&x.Oco==current.Oco?"":x.Oco,CapturedRemaining(x))).ToList();
            // Unknown manual work consumes capacity but is never adopted. Owned wrappers use captured evidence only.
            Order[] actual; lock(f.Account.Orders)actual=f.Account.Orders.ToArray();
            reservations.AddRange(actual.Where(o=>o.Instrument!=null&&o.Instrument.FullName==instrument.FullName&&ExitSide(o.OrderAction)==side&&!Order.IsTerminalState(o.OrderState)&&!(f.PreSessionGhost.Contains(o)&&o.OrderState==OrderState.Initialized&&o.Filled==0)&&FindFollowerLink(f,o,o.OrderId)==null)
                .Select(o=>Tuple.Create(o.Oco,Math.Max(0,o.Quantity-o.Filled))));
            return reservations.Where(x=>string.IsNullOrEmpty(x.Item1)).Sum(x=>x.Item2)+
                reservations.Where(x=>!string.IsNullOrEmpty(x.Item1)&&x.Item1!=current.Oco).GroupBy(x=>x.Item1).Sum(g=>g.Max(x=>x.Item2));
        }
        int AllowedRemaining(CopyLink link)
        {
            int p=link.Exit?ExitPosition(link.Follower):EntryPosition(link.Follower);
            if(link.Exit)
            {
                int closable=link.Latest.Action==OrderAction.Sell ? Math.Max(0,p) : Math.Max(0,-p);
                int ownBudget=closable;
                if(link.Group!=null){var support=GroupCertificate(link.Group);if(!support.Supported||link.Group.Completed)return 0;ownBudget=Math.Min(closable,support.Held);}
                return CopyLedger.ExitBudget(RiskPolicy.ExitRemaining(link.Desired,link.ObservedFilled,ownBudget),closable,ExitReserved(link));
            }
            bool opposite;
            opposite=links.Values.SelectMany(v=>v).Any(x=>x.Follower==link.Follower&&x!=link&&!x.Exit&&x.Order!=null&&CapturedRemaining(x)>0&&x.SubmittedAction!=link.Latest.Action);
            if(opposite||(link.Latest.Action==OrderAction.Buy && p<0)||((link.Latest.Action==OrderAction.SellShort||link.Latest.Action==OrderAction.Sell) && p>0)) { Lock(link.Follower,"Ambiguous reversal blocked"); return 0; }
            int remaining=link.Desired-link.ObservedFilled;
            return RiskPolicy.CanEnter(link.Follower.Settings,link.Follower.Latch,p,PendingEntries(link.Follower,link.Order),remaining) ? remaining : 0;
        }
        SerialWorker NewDispatcher()
        {
            var d=new SerialWorker(ex=>log("PROVIDER DISPATCH ERROR: "+LogExport.Detail(ex)));
            lock(dispatchers)dispatchers.Add(d);
            return d;
        }
        void DisposeDispatchers()
        {
            SerialWorker[] all; lock(dispatchers){all=dispatchers.ToArray();dispatchers.Clear();}
            foreach(var d in all)d.Dispose();
        }
        // Runs ONE provider call on the account's own thread. `done` runs on the ENGINE worker with null on success or the exception.
        // The call counts as in flight until `done` has run, so CanClose / Dispose refuse while any provider call is unresolved.
        // A refused post (engine stopping) never leaks the counter and is never reported as a successful send.
        void Dispatch(EngineAccount f,Action call,Action<Exception> done,string what=null,Action release=null)
        {
            int generation=SessionGeneration;
            var mode=executionMode;
            Interlocked.Increment(ref providerCallsInFlight);
            Action<Exception> finish=err=>
            {
                if(release!=null)release();
                Action fin=()=>{
                    try {done(err);}
                    catch(Exception ex){log("PROVIDER COMPLETION ERROR: "+LogExport.Detail(ex));}
                    finally {Interlocked.Decrement(ref providerCallsInFlight);ReconcileGroups(f);}
                };
                if(!worker.Post(fin))Interlocked.Decrement(ref providerCallsInFlight);
            };
            if(!f.Dispatcher.Post(()=>{
                Exception error=null;
                try
                {
                    if(mode.DryRun||!attached||generation!=SessionGeneration||mode!=executionMode||
                        !Listable(f.Account)||f.Account.Name!=f.AccountKey||f.Connection!=f.Account.Connection)
                        throw new InvalidOperationException("Session or connection changed, "+what+" not sent");
                    call();
                }
                catch(Exception ex){error=ex;if(!(ex is GroupSupportChangedException))f.ProviderFaulted=true;}
                finish(error);
            }))finish(new InvalidOperationException("provider dispatcher stopped; call was NOT sent"));
        }
        void RequestCancel(CopyLink link,string reason)
        {
            var f=link.Follower;var order=link.Order;
            if(DryRun||order==null||link.CancelState!=CommandState.None||Order.IsTerminalState(link.ObservedState)||Order.IsTerminalState(order.OrderState))return;
            link.CancellationRequested=true;link.CancelState=CommandState.Queued;
            Dispatch(f,()=>{
                if(!link.HandedToProvider||Order.IsTerminalState(order.OrderState))return;
                link.CancelState=CommandState.Sent;
                f.Account.Cancel(new[]{order});
            },err=>{
                if(err==null)return;
                if(link.CancelState!=CommandState.Acknowledged)
                    link.CancelState=link.CancelState==CommandState.Sent?CommandState.AcceptanceUnknown:CommandState.Rejected;
                Lock(f,reason+LogExport.Detail(err));
            },"Cancel");
        }
        void Submit(CopyLink link,string errPrefix="Order error: ")
        {
            var f=link.Follower;
            if(!Listable(f.Account)||f.Account.Name!=f.AccountKey||f.Connection!=f.Account.Connection)
            {link.Waiting=false;Lock(f,"Disconnected — no catch-up",true,NotifyPrefs.Disconnect);return;}
            if(!link.Exit && (!entries||!f.Following||f.Paused||f.Latch.Locked||link.Cancelled)) { link.Waiting=false; return; }
            var s=link.Latest;
            if(!(s.Type==OrderType.Market||s.Type==OrderType.Limit||s.Type==OrderType.StopMarket||s.Type==OrderType.StopLimit||s.Type==OrderType.MIT)) { Lock(f,"Unsupported order type"); link.Waiting=false; return; }
            if(DryRun)
            {
                link.Waiting=false;
                if(link.Desired>0)Emit("Preview","Order","Order",f.Account.Name,"DRY RUN would send to "+f.Account.Name+": Submit "+s.Action+" "+link.Desired+" "+s.Type);
                else if(link.Exit&&f.Settings.SizingMode=="Fixed")Emit("Preview","Order","Order",f.Account.Name,"DRY RUN would skip "+f.Account.Name+": "+s.Action+" "+s.Type+" — 0 lots after cumulative sizing");
                return;
            }
            if(link.Exit&&link.Desired==0){link.Waiting=false;return;}
            if(link.Group!=null&&link.Group.Members.Any(x=>x!=link&&(x.SubmissionInFlight||x.Order!=null&&!x.AcceptanceConfirmed&&!Order.IsTerminalState(x.ObservedState))))return;
            var authorization=link.Group!=null?GroupCertificate(link.Group):null;
            if(authorization!=null&&!authorization.Supported)return;
            int qty=AllowedRemaining(link);
            if(qty<=0)
            {
                // Independent exits cannot share capacity. Refuse excess intent without timing out an already protected account.
                if(link.Exit&&link.Group==null&&link.Latest.Type!=OrderType.Market&&!HasPendingEntryWork(f)&&!f.AllocationUncertain&&OwnedPosition(f)!=0&&ExitPosition(f)==OwnedPosition(f)&&
                    ProtectionPlanFor(f).Unprotected==0&&links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x.Exit&&x!=link&&x.Order!=null&&ExitSide(x.SubmittedAction)==ExitSide(link.Latest.Action)&&CapturedRemaining(x)>0)
                        .All(x=>x.AcceptanceConfirmed&&!x.Cancelled&&x.RequestedQuantity==x.ReservedQuantity&&Volatile.Read(ref x.ChangesInFlight)==0))
                {
                    link.Cancelled=true;link.Waiting=false;
                    log(f.Account.Name+": leader exit refused — no independent exit capacity; existing protection retained. Use an explicit shared OCO for alternatives.");
                    return;
                }
                // Only retain delayed protection if THIS copier has an entry link; never adopt an unrelated later position.
                if(link.Exit && (!f.ExitCompleted||link.Group!=null&&!link.Group.Completed) && (HasPendingEntryWork(f)||OwnedPosition(f)!=0) && links.Values.SelectMany(x=>x).Any(x=>x.Follower==f&&!x.Exit&&x.Order!=null&&(!x.Cancelled||x.ObservedFilled>0)))
                { if(DateTime.UtcNow-link.WaitingSince>TimeSpan.FromSeconds(10)){link.Waiting=false;Lock(f,"Exit could not obtain closable exposure within 10s — review protection");}else link.Waiting=true;return; }
                link.Waiting=false; if(link.Exit){f.ExitDroppedNothingToClose=true;f.ExitDroppedAtSequence=link.EntrySequence;log(f.Account.Name+": leader exit ignored, nothing to close");} else log(f.Account.Name+": entry skipped, projected cap / floor quantity"); return;
            }
            int followGeneration=f.FollowGeneration,pauseGeneration=f.PauseGeneration;
            Order order=f.Account.CreateOrder(instrument,s.Action,s.Type,s.Entry,s.Tif,qty,s.Limit,s.Stop,link.Oco,"KTC>"+Guid.NewGuid().ToString("N"),s.Tif==TimeInForce.Gtd?s.Gtd:Core.Globals.MaxDate,null);
            // Linearization: OFF and this authorization share controlGate. Broker calls NEVER hold it.
            // Already authorized work can arrive after OFF; cancellation / terminal acknowledgement is best effort.
            lock(controlGate)
            {
                if(!link.Exit&&(!entries||!f.Following||f.Paused||f.Latch.Locked||link.Cancelled))
                {f.PreSessionGhost.Add(order);link.Cancelled=true;link.Waiting=false;return;}
                link.SubmittedSpec=new DesiredOrderSpec(qty,s.Limit,s.Stop);
                link.Order=order;link.Wrappers.Add(order); link.SubmittedAction=s.Action; link.RequestedQuantity=qty; link.ReservedQuantity=qty; link.ObservedState=OrderState.Submitted; link.Waiting=false; link.SubmissionInFlight=true; ledgerUnresolved=true;
            }
            Dispatch(f,()=>{
                // Linearize at the dispatcher boundary, after all earlier provider operations.
                if(!link.Exit)lock(controlGate)
                {
                    if(!attached||s.Session!=SessionGeneration||s.Execution!=controlGeneration||f.ProviderFaulted||
                        !entries||!f.Following||f.Paused||f.ManualOff||f.Latch.Locked||f.Flattening||link.Cancelled||
                        followGeneration!=f.FollowGeneration||pauseGeneration!=f.PauseGeneration||
                        !Listable(leader)||leader.Name!=leaderKey||leader.Connection!=leaderConnection||
                        !Listable(f.Account)||order.Account!=f.Account||f.Connection!=f.Account.Connection)
                    {
                        throw new GroupSupportChangedException("Entry authorization changed, submission NOT sent");
                    }
                }
                if(link.Exit)lock(controlGate)
                {
                    if(link.Cancelled||authorization!=null&&(f.ProviderFaulted||f.AllocationUncertain||link.Group.Frozen||authorization.Session!=Volatile.Read(ref sessionGeneration)||authorization.Revision!=Volatile.Read(ref link.Group.Revision)||authorization.Frontier!=Volatile.Read(ref f.CapturedCallbacks)||authorization.LeaderFrontier!=Volatile.Read(ref leaderCaptured)))
                        throw new GroupSupportChangedException("waiting protection frontier changed before submit authorization; submission NOT sent");
                }
                link.HandedToProvider=true;
                f.Account.Submit(new[]{order});
            },err=>
            {
                try {
                    if(err!=null&&!link.HandedToProvider)
                    {
                        // No Submit was sent. Discard only this unsent wrapper, then re-evaluate captured evidence.
                        // The wrapper stays in Account.Orders as Initialized: record it as a never-sent copier ghost (inert unless it ever fills).
                        f.PreSessionGhost.Add(order);
                        link.Wrappers.Remove(order);link.Order=null;link.RequestedQuantity=link.ReservedQuantity=0;link.Waiting=link.Exit&&!link.Cancelled&&err is GroupSupportChangedException;
                        if(!link.Waiting)link.Cancelled=true;
                        if(!(err is GroupSupportChangedException))Lock(f,errPrefix+LogExport.Detail(err));
                        log(f.Account.Name+": "+LogExport.Detail(err));
                    }
                    else if(err==null)
                        Emit("Submit","Order","Order",f.Account.Name,"COPY "+f.Account.Name+" "+s.Action+" "+qty+" "+s.Type);
                    else Lock(f,errPrefix+LogExport.Detail(err));
                }
                finally
                {
                    lock(controlGate)link.SubmissionInFlight=false;
                    RecomputeDisablePending(f);
                    if(authorization!=null)MaintainProtection(f);
                    ReconcileCloseEvidence();
                }
            },"Submit "+s.Action+" "+qty+" "+s.Type+(s.Exit?" (exit)":" (entry)")+" on "+instrument.FullName);
        }
        void Change(CopyLink link,string errPrefix="Manage error: ")
        {
            var f=link.Follower; var order=link.Order; var s=link.Latest;
            if(DryRun||order==null||Order.IsTerminalState(link.ObservedState)||Order.IsTerminalState(order.OrderState)||f.Flattening||!link.AcceptanceConfirmed)return;
            if(!Connected(f.Account)) { Lock(f,"Disconnected — protection may be stale");return; }
            CheckRisk(f);
            if(Order.IsTerminalState(order.OrderState)||link.Cancelled)return;
            if(!link.Exit&&(!f.Following||f.Latch.Locked))return;
            // A market fill can consume these claims before Position catches up. Leave an
            // unsupported group untouched while CheckRisk applies the normal position grace.
            var support=link.Group==null?null:GroupCertificate(link.Group,false);
            if(support!=null&&!support.Supported)return;
            // Risk latch/pause must never cancel protection or prohibit price changes / reductions.
            int p=link.Exit?ExitPosition(f):EntryPosition(f);
            if(link.Exit&&p==0&&OwnedPosition(f)!=0) { Lock(f,"Ambiguous flat Position conflicts with owned executions — existing exit left unchanged; manual reconciliation required, coverage unverified");return; }
            // F01: Position can lag behind captured owned fills (or a legitimate external reduction may not be captured yet).
            // While Position is behind owned evidence, never SHRINK any acknowledged exit quantity; price moves still go through.
            // This is a quantity freeze, not a lock: no latch, no cancellation, no shrink. A real reduction is applied once
            // Position and owned evidence agree again; until then the exit may be larger than the position (reversal risk the
            // user must reconcile by hand, see docs/DO-NOT-DO.md).
            bool positionBehindOwned=false;
            if(link.Exit)
            {
                int ownedClosable=s.Action==OrderAction.Sell?Math.Max(0,OwnedPosition(f)):Math.Max(0,-OwnedPosition(f));
                int positionClosable=s.Action==OrderAction.Sell?Math.Max(0,p):Math.Max(0,-p);
                positionBehindOwned=p!=0&&positionClosable<ownedClosable;
            }
            int closable=link.Exit?(s.Action==OrderAction.Sell?Math.Max(0,p):Math.Max(0,-p)):Math.Abs(p);
            int filled=link.ObservedFilled;
            int accountClosable=closable;
            if(support!=null)closable=Math.Min(closable,support.Held);
            int qty=RiskPolicy.ChangeTotal(link.ReservedQuantity,filled,link.Desired,link.Exit,closable,link.Exit?Math.Max(0,ExitReserved(link)-(accountClosable-closable)):PendingEntries(f,order),f.Settings.MaxContracts,entries&&f.Following&&!f.Paused&&!f.Latch.Locked);
            // Effective quantity the provider holds or is about to hold: a Change still in flight counts, not the stale applied value.
            bool changePending=Volatile.Read(ref link.ChangesInFlight)>0||link.AwaitingChangeAck;
            int effectiveQty=changePending?link.SentQty:order.Quantity;
            if(positionBehindOwned&&link.Exit&&qty<effectiveQty)qty=effectiveQty; // freeze quantity, keep price updates
            if(qty<=filled)
            {
                if(link.Group!=null){var proof=GroupCertificate(link.Group);if(!proof.Supported||proof.Held>0||proof.Future>0)return;}
                link.Cancelled=true; link.Waiting=false;RequestCancel(link,errPrefix);
                if(link.Exit&&p==0&&OwnedPosition(f)!=0)Lock(f,"Flat Position conflicts with owned executions — exits cancelled to prevent reversal; review protection");
                return;
            }
            int curQty=effectiveQty; double curLimit=changePending?link.SentLimit:order.LimitPrice, curStop=changePending?link.SentStop:order.StopPrice;
            if(curQty==qty && Math.Abs(curLimit-s.Limit)<1e-9 && Math.Abs(curStop-s.Stop)<1e-9)return;
            link.RequestedQuantity=qty; link.ReservedQuantity=Math.Max(link.ReservedQuantity,qty);
            // The requested values are captured NOW, in a command applied on the account's own thread. Writing them to the shared
            // Order object here and sending later would let a newer Change overwrite an older, still-queued one.
            double wantLimit=s.Limit,wantStop=s.Stop; int wantQty=qty;
            link.SentQty=wantQty; link.SentLimit=wantLimit; link.SentStop=wantStop; link.AwaitingChangeAck=true; Interlocked.Increment(ref link.ChangesInFlight);link.PendingChangeQuantities.Add(wantQty);
            Dispatch(f,()=>{
                order.QuantityChanged=wantQty;order.LimitPriceChanged=wantLimit;order.StopPriceChanged=wantStop;
                f.Account.Change(new[]{order});
            },err=>{
                link.PendingChangeQuantities.Remove(wantQty);
                if(err!=null)Lock(f,errPrefix+LogExport.Detail(err));
            },"Change order",()=>Interlocked.Decrement(ref link.ChangesInFlight));
        }
        void FollowerUpdate(object sender,OrderEventArgs e,int generation,string subscribedInstrument)
        {
            if(DryRun||generation!=Volatile.Read(ref sessionGeneration))return;
            Account account=sender as Account;
            if(e.Order==null||account==null||e.Order.Account!=account||e.Order.Instrument==null||e.Order.Instrument.FullName!=subscribedInstrument)return;
            // Real NinjaTrader raises an Initialized OrderUpdate from CreateOrder, BEFORE Submit, carrying a client id. For a copier wrapper ("KTC>") that is not
            // provider evidence: nothing was sent, nothing can fill. Counting it moved the protection frontier and refused every TP / SL (real NT, 11 followers).
            // Only this exact shape is skipped; a fill, any later state, or a foreign Initialized order is still captured.
            if(e.OrderState==OrderState.Initialized&&e.Filled==0&&e.Order.Name!=null&&e.Order.Name.StartsWith("KTC>",StringComparison.Ordinal))return;
            var capturedAccount=followerView.FirstOrDefault(x=>x.Account==account);
            if(capturedAccount!=null){lock(controlGate)Interlocked.Increment(ref capturedAccount.CapturedCallbacks);}
            var snapshot=new FollowerSnapshot(account,e,generation);
            Order order=snapshot.Wrapper; OrderState eventState=snapshot.State;
            lock(admissionGate)
            {
                if(!attached||snapshot.Session!=Volatile.Read(ref sessionGeneration))return;
                if(snapshot.Filled>0)ledgerUnresolved=true; // Never close across queued execution evidence.
                Interlocked.Increment(ref pendingFollowerCallbacks);
            }
            bool accepted=worker.Post(()=>
            {
                try
                {
                if(!attached||snapshot.Session!=Volatile.Read(ref sessionGeneration)||snapshot.InstrumentName!=instrument.FullName)return;
                var f=followers.FirstOrDefault(x=>x.Account==snapshot.Account); if(f==null)return;
                var link=FindFollowerLink(f,order,snapshot.ProviderId);
                bool firstAck=link!=null&&!link.AcceptanceConfirmed;
                f.LastOrderEventUtc=DateTime.UtcNow;
                if(link==null&&!f.Flattening&&!f.KnownHistory(order,eventState,snapshot.ProviderId,snapshot.Filled)){f.AllocationUncertain=true;Lock(f,"Unknown follower order activity — no adoption / manual review");}
                if(link!=null)
                {
                    // Real providers replace the pre-submit client id (state Initialized) by the exchange id exactly once. Any other change stays ambiguous.
                    bool preSubmitReplacement=link.ProviderIdPreSubmit&&!string.IsNullOrEmpty(snapshot.ProviderId)&&eventState!=OrderState.Initialized;
                    if(!string.IsNullOrEmpty(link.ProviderId)&&snapshot.ProviderId!=link.ProviderId&&!preSubmitReplacement) { link.OwnershipUncertain=true;Lock(f,"Follower provider identity transition ambiguous — captured fill evidence retained, manual recovery required"); }
                    else if(!string.IsNullOrEmpty(snapshot.ProviderId)){link.ProviderId=snapshot.ProviderId;link.ProviderIdPreSubmit=eventState==OrderState.Initialized;}
                    link.Wrappers.Add(order);link.Order=order;
                    if(link.CancellationRequested&&Order.IsTerminalState(eventState))
                        link.CancelState=eventState==OrderState.Rejected?CommandState.Rejected:CommandState.Acknowledged;
                    if(eventState==OrderState.Accepted||eventState==OrderState.Working||eventState==OrderState.TriggerPending||eventState==OrderState.PartFilled||snapshot.Filled>0)link.AcceptanceConfirmed=true;
                    int prior=link.ObservedFilled;
                    if(snapshot.Filled!=prior||Order.IsTerminalState(snapshot.State))link.ExecutionEvidence.Add(snapshot);
                    if(snapshot.Filled<prior||snapshot.Action!=link.SubmittedAction||snapshot.Type!=link.Latest.Type)Lock(f,"Follower execution metadata divergence — manual recovery required",true,NotifyPrefs.Divergence);
                    bool terminalRegression=(link.ObservedState==OrderState.Filled&&eventState!=OrderState.Filled)||(Order.IsTerminalState(link.ObservedState)&&!Order.IsTerminalState(eventState));
                    if(terminalRegression)Lock(f,"Follower terminal-state evidence divergence — older active state cannot revoke terminal acknowledgement; manual recovery required");
                    if(snapshot.Filled!=prior)f.LastFillUtc=DateTime.UtcNow;
                    link.ObservedFilled=Math.Max(prior,snapshot.Filled);
                    if(link.FlatRetired&&snapshot.Filled>prior){f.AllocationUncertain=true;link.OwnershipUncertain=true;Lock(f,"Late execution after provider-confirmed Flat — captured evidence retained; manual reconciliation required");}
                    if(!terminalRegression)
                    {
                        link.ObservedState=eventState;
                        // Cleared only by an answer that carries what was sent (or a terminal state). An answer with other values is either an older
                        // Change still being answered or a Change the provider refused: never re-send in a loop; the next leader move is compared to what was sent.
                        if(Order.IsTerminalState(eventState)||(eventState==OrderState.Accepted||eventState==OrderState.Working||eventState==OrderState.TriggerPending||eventState==OrderState.PartFilled)
                            &&snapshot.Quantity==link.SentQty&&Math.Abs(snapshot.Limit-link.SentLimit)<1e-9&&Math.Abs(snapshot.Stop-link.SentStop)<1e-9)link.AwaitingChangeAck=false;
                        // An old ACK can equal the newest quantity after a 2 -> 4 -> 2 sequence.
                        // Never release a larger reservation when the captured wrapper/dispatch intent
                        // still contradicts that reduction. These hints can refuse release, not certify acceptance.
                        bool reductionCoherent=snapshot.Quantity>=snapshot.WrapperQuantity&&snapshot.Quantity>=snapshot.WrapperQuantityChanged;
                        // Mutable wrapper quantities cannot reveal a larger Change still queued on the dispatcher.
                        // Engine-owned pending command intent can veto release, never certify acceptance.
                        bool pendingLarger=link.PendingChangeQuantities.Any(q=>q>snapshot.Quantity);
                        link.ReservedQuantity=snapshot.Quantity==link.RequestedQuantity&&reductionCoherent&&!pendingLarger?snapshot.Quantity:Math.Max(link.ReservedQuantity,snapshot.Quantity);
                    }
                    if(snapshot.Action!=link.SubmittedAction||snapshot.Type!=link.Latest.Type||(eventState==OrderState.Filled&&snapshot.Filled!=link.RequestedQuantity))
                    {link.OwnershipUncertain=true;if(link.Group!=null)link.Group.Frozen=true;}
                    if(eventState==OrderState.Filled&&snapshot.Filled!=link.RequestedQuantity)
                        Lock(f,"Terminal fill quantity divergence — expected="+link.RequestedQuantity+", observed="+snapshot.Filled+"; no makeup / chase, manual reconciliation required");
                    if(link.Exit&&snapshot.Filled>prior&&!string.IsNullOrEmpty(link.Oco)&&links.Values.SelectMany(v=>v).Any(x=>x!=link&&x.Follower==f&&x.Exit&&x.Oco==link.Oco&&x.ObservedFilled>0))
                        Lock(f,"OCO multiple exits filled — durable divergence lock; provider atomicity not guaranteed, manual recovery required",true,NotifyPrefs.Divergence);
                    if(link.TradeCycleId==f.TradeCycleId&&link.Exit&&link.Group==null&&eventState==OrderState.Filled&&
                        (f.Settings.SizingMode!="Fixed"||OwnedPosition(f)==0))
                    {
                        f.ExitCompleted=true; f.Following=false; link.Cancelled=true; link.Waiting=false;
                        CancelEntries(f);
                        foreach(var waiting in links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x.Exit&&x.Waiting&&x.Order==null&&x.Group==null)) { waiting.Cancelled=true; waiting.Waiting=false; }
                        foreach(var sibling in links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x.Exit&&x!=link&&!string.IsNullOrEmpty(link.Oco)&&x.Oco==link.Oco).ToArray())
                        {
                            sibling.Cancelled=true; sibling.Waiting=false; sibling.OcoRetired=true;
                            RequestCancel(sibling,"OCO cancellation unresolved: ");
                        }
                    }
                    if(link.TradeCycleId==f.TradeCycleId&&link.Exit&&link.Group==null&&(eventState==OrderState.Cancelled||eventState==OrderState.Rejected))
                    {
                        link.Cancelled=true;link.Waiting=false;
                        int owned=OwnedPosition(f);
                        if(f.Settings.SizingMode!="Fixed"||owned==0)
                        {
                            f.ExitCompleted=true;f.Following=false;CancelEntries(f);
                            foreach(var waiting in links.Values.SelectMany(v=>v).Where(x=>x.Follower==f&&x.Exit&&x.Waiting&&x.Order==null&&x.Group==null)) { waiting.Cancelled=true;waiting.Waiting=false; }
                        }
                        bool protectedElsewhere=links.Values.SelectMany(v=>v).Any(x=>x.Follower==f&&x.Exit&&x!=link&&x.Order!=null&&!Order.IsTerminalState(x.Order.OrderState)&&!x.Cancelled);
                        if(owned!=0&&!protectedElsewhere&&!f.Flattening)
                        {
                            // Only the leader's explicit withdrawal of an unfilled partial
                            // limit target is routine. Lost stops, full-size protection,
                            // unexpected cancellation and rejection still lock the account.
                            bool withdrawnTarget=f.Settings.SizingMode=="Fixed"&&eventState==OrderState.Cancelled&&
                                link.CancellationRequested&&link.Latest.State==OrderState.Cancelled&&link.Latest.Type==OrderType.Limit&&
                                link.ObservedFilled==0&&leaderLedger.Filled(link.Latest.Id)==0&&link.RequestedQuantity>0&&
                                Math.Max(link.Desired,link.ReservedQuantity)<Math.Abs((long)owned);
                            if(withdrawnTarget)log(f.Account.Name+": partial limit target cancelled — "+UnprotectedText(f));
                            else Lock(f,"Protective exit terminal with uncovered exposure — manual review required"+(UnprotectedLots(f)>0?" — "+UnprotectedText(f):""));
                        }
                    }
                    if(!link.Exit&&snapshot.Filled>prior&&f.ExitDroppedNothingToClose&&link.EntrySequence<f.ExitDroppedAtSequence&&!f.Flattening&&!f.Latch.Locked)Lock(f,"Entry fill arrived AFTER the leader exit was ignored as 'nothing to close' — no copied exit covers it; manual recovery required; coverage not established"+(UnprotectedLots(f)>0?" — "+UnprotectedText(f):""));
                    if(!link.Exit&&snapshot.Filled>prior&&f.ExitCompleted){f.LateEntryCoverageWarning=true;Lock(f,LateEntryReason+(UnprotectedLots(f)>0?" — "+UnprotectedText(f):""));}
                }
                if(link!=null&&link.Group!=null&&(eventState==OrderState.Cancelled||eventState==OrderState.Rejected))
                {
                    link.Cancelled=true;link.Waiting=false;
                    foreach(var waiting in link.Group.Members.Where(x=>x.Order==null)){waiting.Cancelled=true;waiting.Waiting=false;}
                    RefreshGroupPlan(link.Group);
                    if(!f.Flattening&&!link.FlatRetired&&link.Group.Claims.Sum(x=>x.Captured)>link.Group.Members.Sum(x=>x.ObservedFilled)&&!link.Group.Members.Any(x=>x.Order!=null&&!Order.IsTerminalState(x.ObservedState)&&!x.Cancelled))
                        Lock(f,"Protective group terminal with uncovered allocated exposure — manual recovery required"+(UnprotectedLots(f)>0?" — "+UnprotectedText(f):""));
                }
                RecomputeDisablePending(f);
                if(eventState==OrderState.Rejected&&!(link==null&&f.KnownHistory(order,eventState,snapshot.ProviderId,snapshot.Filled))) Lock(f,"Follower order rejected — review protection"); // rebuilt rejected history is not a new rejection
                CheckRisk(f);
                // An amend received before Submit acceptance must be applied after the captured ACK.
                if(firstAck&&!link.Exit&&link.AcceptanceConfirmed&&link.DesiredSpec!=null&&link.SubmittedSpec!=null&&
                    !link.DesiredSpec.Matches(link.SubmittedSpec.Quantity,link.SubmittedSpec.LimitPrice,link.SubmittedSpec.StopPrice))Change(link);
                MaintainProtection(f);
                }
                finally { Interlocked.Decrement(ref pendingFollowerCallbacks);if(capturedAccount!=null){Interlocked.Increment(ref capturedAccount.AppliedCallbacks);ReconcileGroups(capturedAccount);MaintainProtection(capturedAccount);} ReconcileCloseEvidence(); }
            });
            // A stopped mailbox refuses the work: drop the pending count so CanClose/Dispose cannot wait for it forever.
            // The captured fill evidence (snapshot.Filled>0 => ledgerUnresolved) stays raised on purpose: the fill was never applied.
            if(!accepted)Interlocked.Decrement(ref pendingFollowerCallbacks);
        }
        void ReconcileCloseEvidence()
        {
            if(Volatile.Read(ref pendingFollowerCallbacks)!=0)return;
            // Authorization remains durably latched after a proven clean session detaches.
            bool unresolved=followers.Any(f=>f.EvidenceUnresolved||persistenceFailed.Contains(f)||f.Flattening||OwnedPosition(f)!=0||HasPendingEntryWork(f)||links.Values.SelectMany(v=>v).Any(x=>x.Follower==f&&(x.SubmissionInFlight||(x.Order!=null&&!Order.IsTerminalState(x.ObservedState)))));
            lock(admissionGate){if(pendingFollowerCallbacks==0)ledgerUnresolved=unresolved;}
        }
        void MaintainProtection(EngineAccount f)
        {
            if(DryRun)return;
            ReconcileGroups(f);
            if(f.Flattening)return;
            foreach(var link in links.Values.SelectMany(x=>x).Where(x=>x.Follower==f && x.Waiting && !x.Cancelled && (!x.Exit||!f.ExitCompleted||CertifiedWaitingProtection(x))).ToArray())
            {try{Submit(link,"Delayed exit error: ");}catch(Exception ex){link.Waiting=false;Lock(f,"Delayed exit error: "+LogExport.Detail(ex));}}
            foreach(var link in links.Values.SelectMany(x=>x).Where(x=>x.Follower==f && x.Exit && x.Order!=null && !x.Cancelled && !Order.IsTerminalState(x.Order.OrderState)).ToArray())
            {try{Change(link,"Protection resize error: ");}catch(Exception ex){Lock(f,"Protection resize error: "+LogExport.Detail(ex));}}
        }
        // evidence=false (leader disconnect, follower still connected): authorization lock without an open-evidence hold. Exposure still blocks
        // Stop through CanClose (Clean) and ReconcileCloseEvidence; a disconnected follower or a non-durable lock still holds the session.
        // Real NT 2026-10-21: a flat session could not Stop after a leader disconnect.
        void Lock(EngineAccount f,string reason,bool evidence=true,string code=NotifyPrefs.Lock)
        {
            if(DryRun){log("DRY RUN would lock "+f.Account.Name+": "+reason);return;}
            if(evidence){ f.EvidenceUnresolved=true; ledgerUnresolved=true; f.EvidenceReason=reason; }
            if(!f.Latch.Locked) { f.Latch.Locked=true; f.Latch.Reason=reason; PersistLock(f); if(persistenceFailed.Contains(f))ledgerUnresolved=true; Emit(code,"Lock","Lock",f.Account.Name,f.Account.Name+" LOCK: "+f.Latch.Reason+". Coverage not established; manual reconciliation may be required."); }
            f.Following=false; CancelEntries(f);
            Publish(f);
        }
        void PersistLock(EngineAccount f)
        {
            try { durableLock(f.Account.Name,f.Latch.Reason); }
            catch(Exception ex) { persistenceFailed.Add(f); BlockEntries(); f.Latch.Reason="PERSISTENCE FAILURE — lock not durable; manual recovery required: "+LogExport.Detail(ex)+" | "+f.Latch.Reason; log(f.Account.Name+": "+f.Latch.Reason); }
        }
        // A Position update that trails the order fill by a few milliseconds is normal. Only a divergence that outlives this window is unknown exposure.
        static readonly TimeSpan PositionLagGrace=TimeSpan.FromSeconds(3);
        internal static TimeSpan FlattenConfirmTimeout=TimeSpan.FromSeconds(20);
        // How long a copier exit may stay live on a follower that is already flat before the lock names it (rival 1.7.1.0 lesson: a fill there opens a NEW position).
        internal static TimeSpan LiveExitOnFlatGrace=TimeSpan.FromSeconds(10);
        void ConfirmFlat(EngineAccount f)
        {
            int raw=OwnedPosition(f); f.FlatOffset-=raw;
            foreach(var link in links.Values.SelectMany(v=>v).Where(x=>x.Follower==f)) { link.Cancelled=true; link.Waiting=false;link.FlatRetired=true; }
            // Provider-confirmed Flat consumes the prior round; keep evidence but never allocate its entry lots again.
            foreach(var group in f.ExitGroups.Values){group.FlatRetired=true;group.Demand=0;group.PlannedQuota=0;group.Revision++;}
            Order[] seen; lock(f.Account.Orders)seen=f.Account.Orders.ToArray();
            // The close order is history, never unknown activity. Only TERMINAL orders: a never-sent KTC> ghost (Initialized) passes Clean but must stay
            // exempt only while it stays Initialized and unfilled; recording it as history would wave through a later fill of that object.
            foreach(var o in seen)if(o!=null&&o.Instrument!=null&&o.Instrument.FullName==instrument.FullName&&Order.IsTerminalState(o.OrderState))f.AddHistory(o);
            lock(controlGate){ f.Flattening=false; f.ExitCompleted=true; f.Following=false; }
            // Provider evidence now shows this account flat with nothing working, so it can no longer hold the session open. The risk latch is NOT touched:
            // a locked account stays locked and OFF until the user unlocks it (real NT 2026-10-14: Stop stayed refused after Flatten all until NT restarted).
            if(f.EvidenceUnresolved){f.EvidenceUnresolved=false;f.EvidenceReason=null;log(f.Account.Name+": confirmed flat clears its open-evidence hold; lock kept ("+(f.Latch.Locked?f.Latch.Reason:"not locked")+")");}
            RecomputeDisablePending(f);
            log(f.Account.Name+": Flat confirmed (position 0, nothing working) — OFF; re-follow explicitly to copy again");
            ReconcileCloseEvidence();
        }
        void CheckRisk(EngineAccount f)
        {
            if(DryRun){Publish(f);return;}
            if(!f.Flattening)
            {
                Order[] actual; lock(f.Account.Orders)actual=f.Account.Orders.ToArray();
                if(actual.Any(o=>o.Instrument!=null&&o.Instrument.FullName==instrument.FullName&&(!Order.IsTerminalState(o.OrderState)||o.Filled>0)&&!f.KnownHistory(o,o.OrderState,o.OrderId)&&!(f.PreSessionGhost.Contains(o)&&o.OrderState==OrderState.Initialized&&o.Filled==0)&&FindFollowerLink(f,o,o.OrderId)==null)){f.AllocationUncertain=true;Lock(f,"Unknown follower order / terminal fill evidence — no adoption; manual recovery required");}
                if(Volatile.Read(ref pendingFollowerCallbacks)==0&&links.Values.SelectMany(v=>v).Any(x=>x.Follower==f&&x.Order!=null&&(x.Order.Filled!=x.ObservedFilled||(Order.IsTerminalState(x.Order.OrderState)&&x.Order.OrderState!=x.ObservedState))))
                    Lock(f,"Provider wrapper diverges from captured order / fill evidence — reservations retained; manual recovery required");
                int position=Position(f.Account,instrument), execution=OwnedPosition(f);
                // A copier exit still live on a FLAT follower long after the last fill: if it fills it opens a new position. Name it; never retry the cancel.
                if(position==0&&(DateTime.UtcNow-f.LastFillUtc)>LiveExitOnFlatGrace&&links.Values.SelectMany(v=>v).Any(x=>x.Follower==f&&x.Exit&&x.Order!=null&&!Order.IsTerminalState(x.Order.OrderState)&&(x.Order.OrderState!=OrderState.Initialized||x.Order.Filled>0)))
                {const string why="Exit order still working on a FLAT account — if it fills it opens a NEW position; cancel it in NinjaTrader";if(f.EvidenceReason!=why)Lock(f,why);}
                if(Volatile.Read(ref pendingFollowerCallbacks)<=1&&position!=0&&(execution==0||Math.Sign(position)!=Math.Sign(execution)||Math.Abs((long)position)>Math.Abs((long)execution))&&(DateTime.UtcNow-f.LastFillUtc)>PositionLagGrace)Lock(f,"Position diverges from owned execution ledger — manual recovery required",true,NotifyPrefs.Divergence);
            }
            double raw=f.Account.Get(AccountItem.RealizedProfitLoss,f.Account.Denomination)+f.Account.Get(AccountItem.UnrealizedProfitLoss,f.Account.Denomination);
            double equity=f.Account.Get(AccountItem.NetLiquidation,f.Account.Denomination);
            if(!f.Settings.BaselineSet && RiskPolicy.Finite(raw)) { f.Settings.Baseline=raw; f.Settings.BaselineSet=true; }
            if(RiskPolicy.Finite(equity))f.HighWater=Math.Max(f.HighWater,equity);
            var settings=f.Settings.Clone();
            if(settings.LocalTrail && settings.TrailDistance>0) settings.Floor=Math.Max(settings.Floor,f.HighWater-settings.TrailDistance);
            bool was=f.Latch.Locked;
            RiskPolicy.Evaluate(settings,f.Latch,raw-f.Settings.Baseline,equity,Connected(f.Account));
            if(!was&&f.Latch.Locked){PersistLock(f);Emit(!Connected(f.Account)?NotifyPrefs.Disconnect:NotifyPrefs.Limit,"Lock","Lock",f.Account.Name,f.Account.Name+" LOCK: "+f.Latch.Reason+". Local guard only; coverage not established.");}
            if(f.Latch.Locked) { f.Following=false; CancelEntries(f); }
            if(f.Latch.Locked&&f.Settings.FlatOnLimit&&!f.LimitFlattenSent&&!f.Flattening&&Position(f.Account,instrument)!=0&&(f.Latch.Reason=="Target hit"||f.Latch.Reason=="Daily loss"))
            {
                f.LimitFlattenSent=true; // one request per session, whatever happens next
                log(f.Account.Name+": "+f.Latch.Reason+" with Flat on limit ON — one Flatten request for "+instrument.FullName+", never retried");
                var target=f.Account;var inst=instrument;
                FlattenAccount(target,inst,executionMode);
            }
            Publish(f);
        }
        void Publish(EngineAccount f)
        {
            int generation,processed,session; bool following,pending,locked,paused,armed; string reason;
            lock(controlGate) { generation=f.FollowGeneration; processed=f.ProcessedFollowGeneration; session=sessionGeneration; following=f.Following; pending=f.DisablePending; locked=f.Latch.Locked; reason=f.Latch.Reason; paused=f.Paused; armed=entries; }
            string evidenceReason=f.EvidenceReason;
            if(f.LateEntryCoverageWarning)
            {
                string current=UnprotectedLots(f)>0?LateEntryReason+" — "+UnprotectedText(f):"Late entry fill after exit completion — no currently uncovered lots in captured working-exit evidence; entries remain OFF, review required";
                if(reason!=null&&reason.StartsWith(LateEntryReason,StringComparison.Ordinal))reason=current;
                if(evidenceReason!=null&&evidenceReason.StartsWith(LateEntryReason,StringComparison.Ordinal))evidenceReason=current;
            }
            if(!string.IsNullOrEmpty(evidenceReason)&&reason!=evidenceReason)reason=(string.IsNullOrEmpty(reason)?"":reason+" | ")+evidenceReason;
            bool coverageUnknown=links.Values.SelectMany(v=>v).Any(x=>x.Follower==f&&x.Exit&&x.Order!=null&&!Order.IsTerminalState(x.ObservedState)&&!x.AcceptanceConfirmed);
            if(coverageUnknown)reason=(string.IsNullOrEmpty(reason)?"":reason+" | ")+"Protective coverage unknown — requested, provider acceptance unconfirmed; no retry / chase";
            double realized=f.Account.Get(AccountItem.RealizedProfitLoss,f.Account.Denomination), unrealized=f.Account.Get(AccountItem.UnrealizedProfitLoss,f.Account.Denomination);
            f.Latest=new AccountTelemetry {DryRun=DryRun,TradeCycleId=f.TradeCycleId,Flattening=f.Flattening,Owned=OwnedPosition(f),Unprotected=UnprotectedLots(f),Name=f.Account.Name,Baseline=f.Settings.Baseline,Currency=f.Account.Denomination.ToString(),Connection=Connected(f.Account)?"Connected":"Disconnected",Pnl=realized+unrealized-f.Settings.Baseline,Equity=f.Account.Get(AccountItem.NetLiquidation,f.Account.Denomination),Realized=realized,Unrealized=unrealized,Sod=f.Account.Get(AccountItem.SodLiquidatingValue,f.Account.Denomination),HighWater=f.HighWater,Position=Position(f.Account,instrument),Direction=Position(f.Account,instrument)>0?"Long":Position(f.Account,instrument)<0?"Short":"Flat",Following=following,ExitCompleted=!following&&f.ExitCompleted,FollowGeneration=generation,ProcessedFollowGeneration=processed,SessionGeneration=session,DisablePending=pending,Locked=locked,Reason=reason,Paused=paused,State=locked||coverageUnknown?reason:pending?"OFF — cancellation pending":!following?"OFF / exits managed":paused||!armed?"Paused / exits managed":"Active"};
            telemetry(f.Latest);
        }
        public void Poll()
        {
            if(Interlocked.Exchange(ref pollPending,1)!=0)return;
            if(!worker.Post(()=>{
                try
                {
                    ReviewFlatten();
                    if(!attached)return;
                    if(!Listable(leader)||leader.Connection!=leaderConnection||leader.Name!=leaderKey)
                    {BlockEntries();foreach(var f in followers)Lock(f,"Leader disconnected — no catch-up",!Connected(f.Account),NotifyPrefs.Disconnect);}
                    foreach(var f in followers)
                    {
                        try {CheckRisk(f);MaintainProtection(f);TryAutoRefollow(f);}
                        catch(Exception ex){Lock(f,"Telemetry error: "+LogExport.Detail(ex));}
                    }
                }
                finally{Interlocked.Exchange(ref pollPending,0);}
            }))Interlocked.Exchange(ref pollPending,0);
        }
        void Rearm(EngineAccount f)
        {
            lock(identityGate)foreach(var id in identities.Values)f.Ignored.Add(id);
            if(f.ExitCompleted)f.TradeCycleId++;
            f.ExitCompleted=false;f.ExitDroppedNothingToClose=false;f.ManualOff=false;f.Following=true;
        }
        void TryAutoRefollow(EngineAccount f)
        {
            if(!f.Settings.AutoRefollow||!f.ExitCompleted||f.ManualOff||f.Following||f.Paused||f.Latch.Locked||
                f.Flattening||f.DisablePending||f.ProviderFaulted||f.EvidenceUnresolved||f.AllocationUncertain||
                !entries||ProviderCallsInFlight!=0||!Listable(f.Account)||!Listable(leader)||!Clean(leader,instrument)||
                !Clean(f.Account,instrument)||OwnedPosition(f)!=0||HasPendingEntryWork(f)||
                links.Values.SelectMany(v=>v).Any(x=>x.Follower==f&&x.Order!=null&&!Order.IsTerminalState(x.ObservedState)))return;
            lock(controlGate)
            {
                if(!entries||f.ManualOff||f.Paused||f.FollowGeneration!=f.ProcessedFollowGeneration||
                    leaderCaptured!=leaderApplied||f.CapturedCallbacks!=f.AppliedCallbacks)return;
                Rearm(f);
            }
            Publish(f);log(f.Account.Name+": Auto re-follow enabled for the next trade");
        }
        void CancelEntries(EngineAccount f)
        {
            if(f.Cancelling)return; f.Cancelling=true;
            try
            {
            foreach(var link in links.Values.SelectMany(x=>x).Where(x=>x.Follower==f&&!x.Exit).ToArray())
            {
                link.Cancelled=true; link.Waiting=false;
                RequestCancel(link,"Entry cancellation unresolved: ");
            }
            RecomputeDisablePending(f);
            } finally { f.Cancelling=false; }
        }
        // A never-sent copier ghost (recorded by this session, still Initialized, nothing filled) is not on the market and cannot fill: it never blocks re-follow or abandonment.
        // It stops being inert the moment its state or fill changes; then every normal check applies again.
        static bool Inert(EngineAccount f,Order o){return o!=null&&f.PreSessionGhost.Contains(o)&&o.OrderState==OrderState.Initialized&&o.Filled==0;}
        bool HasPendingEntryWork(EngineAccount f)
        { return links.Values.SelectMany(x=>x).Any(x=>x.Follower==f&&!x.Exit&&(x.SubmissionInFlight||(x.Order!=null&&!Order.IsTerminalState(x.ObservedState)))); }
        void RecomputeDisablePending(EngineAccount f)
        { lock(controlGate)f.DisablePending=!f.Following&&HasPendingEntryWork(f); }
        public int SetFollowing(string accountName,bool enabled)
        {
            var f=followerView.FirstOrDefault(x=>x.Account.Name==accountName); if(f==null)return -1;
            int request;
            lock(controlGate) { request=++f.FollowGeneration; if(!enabled){f.ManualOff=true;f.Following=false;} }
            bool accepted=worker.Post(()=>
            {
                if(!attached||!followers.Contains(f))return;
                if(!enabled) { CancelEntries(f); lock(controlGate)f.ProcessedFollowGeneration=Math.Max(f.ProcessedFollowGeneration,request); Publish(f); return; }
                CheckRisk(f);
                bool clean=Clean(f.Account,instrument)&&OwnedPosition(f)==0&&!ExposureOrders(f).Any(o=>o.Instrument!=null&&o.Instrument.FullName==instrument.FullName&&!Order.IsTerminalState(o.OrderState)&&!Inert(f,o))&&!f.DisablePending&&!f.Latch.Locked&&Connected(f.Account)&&entries&&!f.Flattening;
                lock(controlGate)
                {
                    if(request!=f.FollowGeneration)return;
                    if(clean&&!f.Paused&&!f.Following)Rearm(f);
                    f.ProcessedFollowGeneration=request;
                }
                if(!clean)log(accountName+": Follow refused — clean, connected, unlocked session required");
                Publish(f);
            });
            // A stopped mailbox refused the request: it can never be applied, so never leave it pending and never follow.
            // Following was already forced false for OFF above; an ON request is simply not honoured.
            if(!accepted){lock(controlGate)f.ProcessedFollowGeneration=Math.Max(f.ProcessedFollowGeneration,request);}
            return request;
        }
        public void PauseAccount(string name,bool paused)
        {
            var f=followerView.FirstOrDefault(x=>x.AccountKey==name);if(f==null)return;
            lock(controlGate){f.Paused=paused;f.PauseGeneration++;}
            worker.Post(()=>{if(followers.Contains(f))Publish(f);});
        }
        void BlockEntries() { lock(controlGate) { ++controlGeneration; entries=false; pauseOnly=false; } }
        public bool CanResume { get { return attached && !entries && pauseOnly && !disposed; } }
        public void GuardedPause()
        { lock(controlGate) { ++controlGeneration; pauseOnly=attached&&(entries||pauseOnly); entries=false; } worker.Post(()=>{ // a pause never turns an earlier safety block into a resumable pause
stateChanged(attached,"GUARDED PAUSE — no new entries; existing lifecycle + new exits still managed");log("Paused NEW entries. Working entries may still fill; new exits and changes/cancels remain mirrored. Flatten explicitly to remove exposure.");}); }
        // Resume NEW entries after a guarded pause only. No catch-up: every leader entry seen before this call (including entries opened while
        // paused) stays tombstoned, because the control generation moves forward here and LeaderUpdate stamps each event with the generation
        // it was captured under. It never unlocks, never re-follows and never sends anything by itself. Refused after any safety block.
        public void ResumeEntries()
        {
            int request=Volatile.Read(ref controlGeneration);
            worker.Post(()=>
            {
                string why=null;
                if(disposed||!attached)why="no managed session";
                else if(entries)why="entries are already on";
                else if(!pauseOnly||request!=Volatile.Read(ref controlGeneration))why="entries were stopped by a safety block, not by a pause; Stop when flat, then Start";
                else if(PendingFlatten||ledgerUnresolved||persistenceFailed.Count>0)why="flatten / unresolved execution evidence / persistence failure";
                else if(!Connected(leader))why="leader disconnected";
                else if(links.Count+tombstones.Count>=10000)why="session history bound reached";
                else if(followers.Any(f=>f.AllocationUncertain||f.ProviderFaulted||f.Flattening))why="a follower has an unresolved provider fault or flatten";
                if(why!=null){log("Resume refused: "+why+".");return;}
                lock(controlGate)
                {
                    if(request!=controlGeneration||!pauseOnly){log("Resume refused: entries were stopped by a safety block, not by a pause; Stop when flat, then Start.");return;}
                    ++controlGeneration;entries=true;pauseOnly=false;
                }
                stateChanged(true,"COPYING — "+leader.Name+" / "+instrument.FullName);
                log("Resumed NEW entries. Leader entries seen while paused are NOT copied; only later new entries are. Locked or unticked followers stay as they are.");
                foreach(var f in followers)Publish(f);
            });
        }
        public void StopFlat()
        {
            BlockEntries();
            worker.Post(()=>{ if(!attached)return; if(!TryDetach()) { stateChanged(true,"GUARDED PAUSE — stop blocked until owned executions reconcile flat / no working orders");log("Stop refused: unresolved execution / order evidence. Manual reconciliation required; coverage is not guaranteed."); return;} });
        }
        bool TryDetach()
        {
            if(!CanClose())return false; // Collection reads stay outside the admission gate.
            lock(admissionGate)
            {
                // Already detached (for example StopFlat, then Dispose): the session is closed, report success but do not run the detach side effects a second time.
                if(!attached)return true;
                if(PendingFlatten||pendingFollowerCallbacks!=0||providerCallsInFlight!=0||ledgerUnresolved)return false;
                entries=false;attached=false;Interlocked.Increment(ref sessionGeneration);followerView=new EngineAccount[0];
            }
            FinishDetach();return true;
        }
        void Detach()
        {
            lock(admissionGate){entries=false;attached=false;Interlocked.Increment(ref sessionGeneration);followerView=new EngineAccount[0];}
            FinishDetach();
        }
        void FinishDetach()
        {
            if(leader!=null&&leaderHandler!=null)leader.OrderUpdate-=leaderHandler;
            foreach(var f in followers)if(followerHandler!=null)f.Account.OrderUpdate-=followerHandler;
            followers.Clear();links.Clear();tombstones.Clear();lastFlatten=null;persistenceFailed.Clear();
            leaderHandler=null;followerHandler=null;leaderConnection=null;leaderKey=null;
            lock(identityGate){identities.Clear();providerIdentities.Clear();wrapperProviderIds.Clear();preSubmitProviderIds.Clear();}
            leader=null;instrument=null;sessionAccounts=new Account[0];ledgerUnresolved=false;pauseOnly=false;
            DisposeDispatchers();executionMode=ExecutionMode.Standard;
            SessionOwnership.Release(this);stateChanged(false,"DISARMED — explicit Start required");
        }
        int outstandingFlatten;
        public bool PendingFlatten { get{return Volatile.Read(ref outstandingFlatten)>0;} }
        public bool CanUnlock(string name)
        {return !attached&&!PendingFlatten&&!RequiresReconciliation(name)&&!SessionOwnership.Owned("account:"+name);}
        public bool RequiresReconciliation(string name)
        {return Snapshot.Reconciliation.Any(i=>i.AccountKey==name);}
        public void FlattenAccount(Account target,Instrument inst,ExecutionMode mode,bool includeLeader=false)
        {Flatten(new[]{target},inst,mode,includeLeader);}
        public void FlattenSelected(IEnumerable<Account> selected,Instrument inst,ExecutionMode mode,bool includeLeader=false)
        {Flatten(selected==null?null:selected.ToArray(),inst,mode,includeLeader);}
        public void FlattenManagedFollowers(ExecutionMode mode,bool includeLeader=false)
        {
            if(!attached)return;
            var targets=followerView.Select(f=>f.Account).ToList();
            if(includeLeader)targets.Add(leader);
            Flatten(targets.ToArray(),instrument,mode,includeLeader);
        }
        public void Flatten(Account[] targets,Instrument inst,ExecutionMode mode,bool includeLeader=false)
        {
            if(mode==null||inst==null||string.IsNullOrWhiteSpace(inst.FullName)||targets==null||targets.Length==0)
            {log("Flatten refused: no accounts or instrument.");return;}
            var frozen=(Account[])targets.Clone();
            if(frozen.Any(a=>!Listable(a)||string.IsNullOrWhiteSpace(a.Name))||frozen.Select(a=>a.Name).Distinct().Count()!=frozen.Length)
            {log("Flatten refused: invalid, duplicate or disconnected account.");return;}
            var scope=frozen.Select(a=>new {Target=a,a.Name,a.Connection}).ToArray();
            var generation=SessionGeneration;string contract=inst.FullName;
            if(mode.DryRun)
            {
                foreach(var x in scope)log("DRY RUN would send to "+x.Name+": Flatten "+contract);
                return;
            }
            if(disposed||attached&&(DryRun||instrument==null||instrument.FullName!=contract||!includeLeader&&frozen.Contains(leader)))
            {log("Flatten refused: session mode, leader or instrument mismatch.");return;}
            // Veto queued entries immediately, even if the worker is still inside CreateOrder.
            lock(controlGate)
            {
                foreach(var f in followerView.Where(f=>frozen.Contains(f.Account))){f.ManualOff=true;f.Following=false;}
                if(attached&&frozen.Contains(leader))BlockEntries();
            }
            Interlocked.Increment(ref outstandingFlatten);
            if(!worker.Post(()=>{
                try
                {
                    if(disposed||generation!=SessionGeneration||inst.FullName!=contract||attached&&(DryRun||
                        frozen.Contains(leader)&&(leader.Connection!=leaderConnection||leader.Name!=leaderKey)||
                        followers.Any(f=>frozen.Contains(f.Account)&&(f.Account.Name!=f.AccountKey||f.Connection!=f.Account.Connection)))||
                        scope.Any(x=>!Listable(x.Target)||x.Target.Name!=x.Name||x.Target.Connection!=x.Connection||
                            attached&&sessionAccounts.Any(a=>a.Name==x.Name&&a!=x.Target)))
                    {log("Flatten refused: session or account changed.");return;}
                    if(attached&&frozen.Contains(leader)&&followers.Any(f=>!frozen.Contains(f.Account)&&!Clean(f.Account,instrument)))
                    {log("Flatten leader blocked: other managed followers still have exposure/working orders.");return;}
                    foreach(var x in scope.Where(x=>flatten.Find(x.Name)!=null))
                        log(x.Name+": Flatten already in progress — not sent again");
                    var fresh=scope.Where(x=>flatten.Find(x.Name)==null).ToArray();
                    if(!SessionOwnership.Acquire(fresh.Select(x=>"account:"+x.Name),this))
                    {log("Flatten blocked: another copier owns an account in this scope.");return;}
                    foreach(var x in fresh)BeginFlatten(x.Target,inst,mode);
                }
                finally{Interlocked.Decrement(ref outstandingFlatten);}
            }))Interlocked.Decrement(ref outstandingFlatten);
        }
        void BeginFlatten(Account target,Instrument inst,ExecutionMode mode)
        {
            var f=followers.FirstOrDefault(x=>x.Account==target);
            var r=flatten.Begin(target,inst,f,SessionGeneration,mode);
            Interlocked.Increment(ref outstandingFlatten);
            if(f!=null)
            {
                lock(controlGate){f.Flattening=true;f.ManualOff=true;f.Following=false;}
                CancelEntries(f);
                r.Dispatcher=f.Dispatcher;
            }
            else
            {
                r.Dispatcher=NewDispatcher();
                r.Observer=(sender,args)=>{
                    if(args.Order!=null&&args.Order.Instrument!=null&&args.Order.Instrument.FullName==r.Item.InstrumentKey)
                        Interlocked.Exchange(ref r.LastCallbackTicks,DateTime.UtcNow.Ticks);
                };
                target.OrderUpdate+=r.Observer;
            }
            r.Item.State=FlattenState.Dispatching;
            Interlocked.Increment(ref providerCallsInFlight);
            if(!r.Dispatcher.Post(()=>{
                Exception error=null;
                try
                {
                    if(disposed||mode.DryRun||r.Item.SessionGeneration!=SessionGeneration||!Listable(target)||
                        target.Name!=r.Item.AccountKey||target.Connection!=r.Connection||inst.FullName!=r.Item.InstrumentKey)
                        throw new InvalidOperationException("Flatten authorization changed");
                    target.Flatten(new[]{inst});
                }
                catch(Exception ex){error=ex;}
                if(!worker.Post(()=>FlattenReturned(r,error)))Interlocked.Decrement(ref providerCallsInFlight);
            }))FlattenReturned(r,new InvalidOperationException("Flatten dispatcher unavailable"));
            if(f!=null)Publish(f);
        }
        void FlattenReturned(FlattenCoordinator.Request r,Exception error)
        {
            Interlocked.Decrement(ref providerCallsInFlight);
            r.DispatchComplete=true;
            var i=r.Item;i.LastEvidenceUtc=DateTime.UtcNow;
            if(error!=null)
            {
                i.State=FlattenState.AcceptanceUnknown;i.Reason="Flatten acceptance uncertain — verify provider state manually";
                if(attached)BlockEntries();
                if(r.Follower!=null)Lock(r.Follower,i.Reason+"; existing protection retained; duplicate reductions blocked until explicit provider reconciliation: "+LogExport.Detail(error));
                Emit(NotifyPrefs.FlattenUnknown,"Error","Order",i.AccountKey,"FLATTEN FAILED "+i.AccountKey+": "+LogExport.Detail(error),i.RequestId);
            }
            else
            {
                if(i.State==FlattenState.Dispatching)i.State=FlattenState.AwaitingEvidence;
                Emit("FlattenRequested","Order","Order",i.AccountKey,"Flatten request: "+i.AccountKey+" / "+i.InstrumentKey+" — verify flat",i.RequestId);
            }
            ReadEvidence(r);
        }
        bool ReadEvidence(FlattenCoordinator.Request r)
        {
            var i=r.Item;var f=r.Follower;var a=r.Target;
            long frontier=Interlocked.Read(ref r.LastCallbackTicks);
            i.Position=Position(a,r.Instrument);i.Owned=f==null?0:OwnedPosition(f);
            lock(a.Orders)i.WorkingOrders=a.Orders.Count(o=>BlocksStart(o,r.Instrument));
            i.Connected=Listable(a)&&a.Name==i.AccountKey&&a.Connection==r.Connection;
            i.ProviderCalls=ProviderCallsInFlight;
            i.PendingCallbacks=Volatile.Read(ref pendingFollowerCallbacks)+Volatile.Read(ref leaderCaptured)-Volatile.Read(ref leaderApplied);
            var last=f==null?new DateTime(frontier,DateTimeKind.Utc):f.LastOrderEventUtc;
            if(last>i.LastEvidenceUtc)i.LastEvidenceUtc=last;
            return r.DispatchComplete&&i.SessionGeneration==SessionGeneration&&i.Connected&&i.ProviderCalls==0&&i.PendingCallbacks==0&&
                frontier==Interlocked.Read(ref r.LastCallbackTicks)&&
                (f==null||Volatile.Read(ref f.CapturedCallbacks)==Volatile.Read(ref f.AppliedCallbacks)&&!HasPendingEntryWork(f)&&
                    !links.Values.SelectMany(v=>v).Any(x=>x.Follower==f&&(x.SubmissionInFlight||x.ChangesInFlight>0||
                        x.Order!=null&&(!Order.IsTerminalState(x.ObservedState)&&Order.IsTerminalState(x.Order.OrderState)||x.ObservedFilled!=x.Order.Filled))));
        }
        bool VerifiedFlat(FlattenCoordinator.Request r)
        {
            var f=r.Follower;
            return ReadEvidence(r)&&r.Item.Position==0&&r.Item.WorkingOrders==0&&DateTime.UtcNow-r.Item.LastEvidenceUtc>PositionLagGrace&&
                (f==null||!links.Values.SelectMany(v=>v).Any(x=>x.Follower==f&&x.Order!=null&&!Order.IsTerminalState(x.ObservedState)))&&
                Clean(r.Target,r.Instrument)&&ProviderCallsInFlight==0&&Volatile.Read(ref pendingFollowerCallbacks)==0&&
                (f==null?Interlocked.Read(ref r.LastCallbackTicks)<=r.Item.LastEvidenceUtc.Ticks:
                    Volatile.Read(ref f.CapturedCallbacks)==Volatile.Read(ref f.AppliedCallbacks));
        }
        void ReviewFlatten()
        {
            foreach(var r in flatten.Pending.ToArray())
            {
                if(VerifiedFlat(r)&&r.Item.State==FlattenState.AwaitingEvidence){EndFlatten(r,true);continue;}
                if((r.Item.State==FlattenState.AwaitingEvidence||r.Item.State==FlattenState.Dispatching)&&DateTime.UtcNow-r.Item.RequestedUtc>FlattenConfirmTimeout)
                {
                    r.Item.State=FlattenState.ManualReconciliation;
                    r.Item.Reason="Flatten unconfirmed — no concurrent recovery exits authorized; verify provider state manually before explicit abandonment";
                    if(r.Follower!=null)Lock(r.Follower,r.Item.Reason);
                    Emit(NotifyPrefs.FlattenUnknown,"Error","Order",r.Item.AccountKey,r.Item.Reason,r.Item.RequestId);
                }
            }
        }
        void EndFlatten(FlattenCoordinator.Request r,bool confirmed)
        {
            var f=r.Follower;var i=r.Item;
            if(confirmed)
            {
                i.State=FlattenState.ConfirmedFlat;
                if(f!=null){ConfirmFlat(f);Publish(f);}
                else log(i.AccountKey+": Flat confirmed");
            }
            else if(f!=null)
            {
                f.Flattening=false;
                Lock(f,"Manual flatten abandonment — entries locked; only explicit leader exits managed, no autonomous protection / provider guarantee");
                MaintainProtection(f);
            }
            if(r.Observer!=null)
            {
                r.Target.OrderUpdate-=r.Observer;
                lock(dispatchers)dispatchers.Remove(r.Dispatcher);
                r.Dispatcher.Dispose();
            }
            i.Reason=confirmed?"Confirmed flat":"Manually abandoned after provider reconciliation";
            lastFlatten=i.Copy();
            flatten.End(r);
            if(!sessionAccounts.Contains(r.Target))SessionOwnership.Release("account:"+i.AccountKey,this);
            Interlocked.Decrement(ref outstandingFlatten);
            ReconcileCloseEvidence();
        }
        // Bind operator confirmation to the request visible when the button was pressed.
        public void AcknowledgeFlattenConfirmed(string accountName){Acknowledge(accountName,true);}
        public void AcknowledgeFlattenAbandoned(string accountName){Acknowledge(accountName,false);}
        void Acknowledge(string accountName,bool confirmed)
        {
            var seen=Snapshot.Reconciliation.FirstOrDefault(i=>i.AccountKey==accountName);
            if(seen==null)return;
            worker.Post(()=>{
                var r=flatten.Find(accountName);
                if(r==null||r.Item.RequestId!=seen.RequestId)return;
                if(confirmed)
                {
                    if(!VerifiedFlat(r)){log(accountName+": verified flat refused — evidence not settled");return;}
                }
                else
                {
                    var f=r.Follower;
                    if(!ReadEvidence(r)||r.Item.Position==0||f!=null&&r.Item.Position!=r.Item.Owned)
                    {log(accountName+": flatten abandonment refused — exposure evidence unresolved");return;}
                    if(f==null?r.Item.WorkingOrders>0:ExposureOrders(f).Any(o=>BlocksStart(o,r.Instrument)&&FindFollowerLink(f,o,o.OrderId)==null))
                    {log(accountName+": flatten abandonment refused — working orders remain");return;}
                }
                EndFlatten(r,confirmed);
            });
        }
        public bool CanClose()
        {
            if(PendingFlatten||ProviderCallsInFlight!=0)return false;
            if(!attached)return true;
            int session=Volatile.Read(ref sessionGeneration);Account[] accounts=sessionAccounts;
            if(Volatile.Read(ref pendingFollowerCallbacks)!=0||Volatile.Read(ref providerCallsInFlight)!=0||ledgerUnresolved||instrument==null)return false;
            if(!accounts.All(a=>Clean(a,instrument)))return false;
            // Provider collection reads can block while immutable callbacks are admitted or applied.
            // The frontier checked BEFORE those reads cannot certify their eventual clean result.
            return attached&&session==Volatile.Read(ref sessionGeneration)&&Volatile.Read(ref pendingFollowerCallbacks)==0
                &&Volatile.Read(ref providerCallsInFlight)==0&&!ledgerUnresolved;
        }
        public void Dispose()
        {
            if(disposed)return;BlockEntries();
            if(!CanClose()){log("Close refused: owned executions / orders unresolved; callbacks and ownership retained. Resolve manually before closing.");return;}
            Action close=()=>
            {
                if(disposed)return;
                if(!TryDetach()){log("Close refused: owned executions / orders unresolved; callbacks and ownership retained. Resolve manually before closing.");return;}
                disposed=true;worker.Dispose();DisposeDispatchers();
            };
            if(worker.IsCurrentThread){close();return;}
            var complete=new System.Threading.Tasks.TaskCompletionSource<bool>();
            if(!worker.Post(()=>{try{close();}finally{complete.TrySetResult(true);}}))return;
            // A timeout never stops admission or discards accepted work; the queued decision still runs.
            complete.Task.Wait(3000);
        }
    }
    public sealed class AccountRow : INotifyPropertyChanged
    {
        internal Account Account;
        public RiskSettings Settings = new RiskSettings();
        public RiskLatch Latch = new RiskLatch();
        public string Name { get; set; }
        public string Role { get; set; }
        // 0 for the leader so the account tables always list it first (user request); every column sort keeps it on top.
        public int LeaderRank {get{return Role=="Leader"?0:1;}}
        public string Currency { get; set; }
        public string Connection { get; set; }
        public string Status { get; set; }
        // Shown text for the Settings table: Status / Connection hold English codes (logic and sorting use them); the cell shows the picked language.
        public string StatusShown {get{return ExitClosed?Lang.T("Closed · re-follow"):Lang.Show(Status??"");}}
        public string ConnectionShown {get{return Lang.Show(Connection??"");}}
        public double Pnl { get; set; }
        // 1 profit, -1 loss, 0 flat or unknown (NaN). Cents below half a cent count as zero so rounding noise is not coloured.
        public int PnlSign {get{return double.IsNaN(Pnl)||double.IsInfinity(Pnl)||Math.Abs(Pnl)<0.005?0:Pnl>0?1:-1;}}
        public double Equity { get; set; }
        public double CashBalance {get;set;}=double.NaN;
        public string CurrencyCode {get{return string.IsNullOrWhiteSpace(Currency)?"CCY?":MonitorSummary.IsoCode(Currency);}}
        public string BalanceText {get{return (Connection=="Connected"||Connection=="Synthetic")&&RiskPolicy.Finite(CashBalance)?MonitorSummary.Money(CashBalance,ShowCurrency?Currency:""):"\u2014";}}
        // Tooltip of the balance cell, in the picked language. {3} stays empty: the amount already carries its currency symbol.
        public string BalanceDetail {get{return Lang.F("CashValue · {0} · {1}\nNetLiquidation (net equity, NOT cash balance): {2} {3}\nAccount.Get reports provider values; currency argument does not convert. Dash = unavailable/disconnected. Synthetic rows are not broker data.",Name,BalanceText,(Connection=="Connected"||Connection=="Synthetic")&&RiskPolicy.Finite(Equity)?MonitorSummary.Money(Equity,Currency):"\u2014","");}}
        public double Realized { get; set; }
        public double Unrealized { get; set; }
        public double Sod { get; set; }
        public int Position { get; set; }
        EvidenceMark evidence;
        PositionConsistencyStatus consistencyKind=PositionConsistencyStatus.Unavailable;
        PositionConsistencyResult consistencyResult;
        public string ConsistencyBadge { get { return consistencyResult==null?PositionConsistency.Dash:consistencyResult.Badge; } }
        // Shown text: "wait" / "n/a" translated; qty±N, avg ±Nt and adverse stay as documented tokens (unknown keys fall back to English).
        public string ConsistencyBadgeShown { get { return Lang.T(ConsistencyBadge); } }
        public string ConsistencyStatus { get { return consistencyKind.ToString(); } }
        public string ConsistencyTip { get { return PositionConsistency.FormatTip(consistencyResult); } }
        public Brush ConsistencyInk
        {
            get
            {
                switch(consistencyKind)
                {
                    case PositionConsistencyStatus.QtyDiverge: return DashboardView.Bad;
                    case PositionConsistencyStatus.PriceDiverge: return DashboardView.Warn;
                    case PositionConsistencyStatus.WaitingReports: return DashboardView.Warn;
                    case PositionConsistencyStatus.QtyMatch: return DashboardView.Good;
                    case PositionConsistencyStatus.Unavailable: return DashboardView.Muted;
                    default: throw PositionConsistency.Unexpected(consistencyKind);
                }
            }
        }
        internal PositionSnap ObservedSnap;
        internal PositionSnap Observe(string instrument,bool connected,bool contractsVerified,bool readSucceeded,int signedQty,bool hasAverage,double average,DateTime nowUtc)
        {
            var snap=new PositionSnap{Sizing=Settings,Instrument=instrument??"",Connected=connected,ContractsVerified=contractsVerified,Ratio=Settings==null?double.NaN:Settings.Ratio,MaxContracts=Settings==null?0:Settings.MaxContracts,SignedQuantity=signedQty};
            if(readSucceeded&&contractsVerified)
            {
                evidence=PositionConsistency.Note(evidence,signedQty,hasAverage,average,nowUtc);
                snap.ReadUtc=nowUtc;snap.HasAveragePrice=hasAverage;snap.AveragePrice=hasAverage?average:0;
            }
            snap.EvidenceVersion=evidence.Version;snap.EvidenceUtc=evidence.EvidenceUtc;
            ObservedSnap=snap;return snap;
        }
        internal void ApplyConsistency(PositionConsistencyResult result)
        {
            var next=result??PositionConsistency.NotComparable();
            if(consistencyResult!=null&&consistencyKind==next.Status&&consistencyResult.Badge==next.Badge&&consistencyResult.Reason==next.Reason&&consistencyResult.QtyDelta==next.QtyDelta&&consistencyResult.PriceDeltaTicks==next.PriceDeltaTicks&&consistencyResult.AdverseTicks==next.AdverseTicks&&consistencyResult.ExpectedQuantity==next.ExpectedQuantity)return;
            consistencyResult=next;consistencyKind=next.Status;Changed();
        }
        public bool Paused { get; set; }
        bool enabled;
        public bool DisablePending {get;set;}
        public event Action<AccountRow,bool> FollowRequested;
        public bool Enabled {get{return enabled;}set{if(value&&(!CanFollow||Latch.Locked||DisablePending))return;if(enabled==value&&(value||!FollowPending))return;enabled=value;Changed();var h=FollowRequested;if(h!=null)h(this,value);}}
        int latestFollowSession=-1,latestFollowGeneration;
        public bool FollowPending {get;private set;}
        internal void SyncFollowing(bool following,bool pending){enabled=following&&!Latch.Locked;DisablePending=pending;FollowPending=false;Changed();}
        internal void InvalidateSessionActivity(){ExitClosed=false;UserFlattened=false;FollowPending=false;DisablePending=false;Paused=false;Status="Disarmed";latestFollowSession=-1;latestFollowGeneration=0;Changed();}
        internal void TrackFollowRequest(int session,int generation,bool following)
        {
            if(session!=latestFollowSession){latestFollowSession=session;latestFollowGeneration=0;}
            latestFollowGeneration=Math.Max(latestFollowGeneration,generation);enabled=false;FollowPending=following;DisablePending=!following;Changed();
        }
        internal bool ApplyTelemetry(AccountTelemetry t,int currentSession)
        {
            if(t.Name!=Name||t.SessionGeneration!=currentSession)return false;
            if(latestFollowSession==t.SessionGeneration&&t.FollowGeneration<latestFollowGeneration)return false;
            latestFollowSession=t.SessionGeneration;latestFollowGeneration=t.FollowGeneration;
            Pnl=t.Pnl;Equity=t.Equity;Realized=t.Realized;Unrealized=t.Unrealized;Sod=t.Sod;Position=t.Position;Connection=t.Connection;Status=t.State;Paused=t.Paused;ExitClosed=t.ExitCompleted&&!t.Following&&!t.Locked;if(t.Following)UserFlattened=false;
            FlattenPending=t.Flattening;
            if(t.Locked&&!Latch.Locked){Latch.Locked=true;Latch.Reason=t.Reason;}
            if(!t.DryRun){Settings.HighWater=t.HighWater;Settings.Baseline=t.Baseline;Settings.BaselineSet=true;}
            if(t.ProcessedFollowGeneration==latestFollowGeneration)SyncFollowing(t.Following,t.DisablePending);else Changed();return true;
        }
        public bool CopyAtm {get{return Settings.CopyAtm;}set{Settings.CopyAtm=value;Changed();}}
        public bool FlatOnLimit {get{return Settings.FlatOnLimit;}set{Settings.FlatOnLimit=value;Changed();}}
        public bool AutoRefollow {get{return Settings.AutoRefollow;}set{Settings.AutoRefollow=value;Changed();}}
        // The engine turned following off because this follower's copied exit completed ("closed · re-follow"). A user OFF never sets it.
        public bool ExitClosed {get;private set;}
        // Set when the user confirmed a Flat / Flatten for this account; cleared once the engine reports it following again. Auto re-follow skips it.
        public bool UserFlattened {get;set;}
        public string OnDivergence {get{return Settings.OnDivergence;}set{if(!DivergenceChoice.IsValid(value))throw new ArgumentException(Lang.T("Divergence must lock and notify"));Settings.OnDivergence=value;Changed();}}
        internal bool FlattenPending;
        internal bool ShowCurrency=true,Editable=true,Managed,SessionAttached,SessionPaused,SessionFault,Demo;
        public bool CanEdit {get{return Editable;}}
        public bool CanTick {get{return !Demo&&CanFollow&&(!SessionAttached||Managed)&&!Latch.Locked&&!DisablePending&&!FlattenPending;}}
        public bool CanPause {get{return !Demo&&Managed&&!Latch.Locked;}}
        public string PauseLabel {get{return Lang.T(Paused?"Resume":"Pause");}}
        public string DisplayName
        {
            get
            {
                string alias=string.IsNullOrWhiteSpace(Alias)?ColumnPrefs.DefaultAlias(Name):Alias;
                string tail=Name!=null&&Name.Length>=4?Name.Substring(Name.Length-4):Name;
                return string.IsNullOrEmpty(tail)||alias.EndsWith(tail,StringComparison.Ordinal)?alias:alias+" · "+tail;
            }
        }
        public string Firm {get{return !string.IsNullOrEmpty(Group)?Group:Preset=="Custom"?Lang.T("Other"):Preset.Split('/')[0].Trim();}}
        public string RuntimeSummary {get{return Lang.T("Observed Baseline")+"  "+(Settings.BaselineSet?Settings.Baseline.ToString("N2"):"—")+"\n"+
            Lang.T("Local High-Water")+"  "+Settings.HighWater.ToString("N2")+"\n"+Lang.T("Lock / Reconciliation")+"  "+
            (FlattenPending?Lang.T("Pending"):Latch.Locked?Lang.Show(Latch.Reason):StateText);}}
        public string SignedQty {get{return Position.ToString("+0;-0;0",CultureInfo.InvariantCulture);}}
        public int FixedQty {get{return Settings.FixedQuantity;}}
        public string CapText {get{return Lang.T(Settings.CapBehavior);}}
        public string SizeText {get{return Role=="Leader"?"—":Lang.F("{0} · max {1}",Settings.SizingMode=="Fixed"?Lang.F("Fix {0}",FixedQty):RatioText+"×",MaxContracts);}}
        public string PnlText {get{return MonitorSummary.Money(Pnl,ShowCurrency?Currency:"");}}
        public Brush PnlInk {get{return PnlSign==0?DashboardView.Ink:PnlSign>0?DashboardView.Good:DashboardView.Bad;}}
        public bool CanFlat {get{return !Demo&&Role!="Leader"&&CanFollow&&Connection!="Disconnected"&&Account!=null&&!FlattenPending;}}
        public bool CanFollow {get{return Role!="Leader"&&(Account!=null?CopierEngine.Listable(Account):Connection=="Synthetic");}}
        public Brush ConnLight {get{return Connection=="Connected"?DashboardView.Good:Connection=="Disconnected"?DashboardView.Bad:Connection=="Synthetic"||Connection=="Connecting"?DashboardView.Warn:DashboardView.Off;}}
        public Brush StateLight {get{return Latch.Locked||Status=="Telemetry error"?DashboardView.Bad:Paused||Status=="Target hit"||(Status??"").IndexOf("pause",StringComparison.OrdinalIgnoreCase)>=0?DashboardView.Warn:Status=="Active"?DashboardView.Good:DashboardView.Off;}}
        public string AccountPrefix {get{string n=Name??"";return n.Length>12?n.Substring(0,n.Length-4):n;}}
        public string AccountSuffix {get{string n=Name??"";return n.Length>12?n.Substring(n.Length-4):"";}}
        public string StateText {get{return Lang.T(StateLabel);}}
        public string StateLabel {get{return FlattenPending?"Pending":DisablePending?"Cancelling":FollowPending?"Rechecking":Latch.Locked?"Locked":Status=="Telemetry error"||SessionFault&&Enabled?"Error":Paused||SessionPaused&&Enabled?"Paused":Role=="Leader"?"Leader":Status=="Active"&&Enabled?"Copying":Connection=="Disconnected"?"Offline":Status=="Demo only"?"Demo":ExitClosed?"Closed":Enabled?"Selected":"Off";}}
        public Brush StateInk {get{return DisablePending?DashboardView.Warn:Latch.Locked||Status=="Telemetry error"?DashboardView.Bad:StateLabel=="Copying"?DashboardView.Good:StateLabel=="Error"?DashboardView.Bad:StateLabel=="Paused"||FlattenPending?DashboardView.Warn:DashboardView.Muted;}}
        // Advisory only (never blocks). Reference lot size is the dashboard's current reference; see SettingsAdvice.
        internal static int AdviceReferenceLots=2;
        public string Advice {get{return SettingsAdvice.For(Settings,Role,AdviceReferenceLots);}}
        public string StateDetail {get{return Name+" · "+Lang.T(Role)+" · "+Lang.Show(Status)+(DisablePending?Lang.T(" · cancellation not confirmed"):"")+(Latch.Locked?" · "+Lang.Show(Latch.Reason):"")+(Advice.Length>0?Lang.T(" · NOTE: ")+Lang.Show(Advice):"")+" · "+Currency;}}
        public string Alias { get {return Settings.Alias;} set {Settings.Alias=value ?? "";} }
        public string Group { get {return Settings.Group;} set {Settings.Group=value ?? "";} }
        public double Ratio { get {return Settings.Ratio;} set {if(!RiskPolicy.Finite(value)||value<=0)throw new ArgumentException(Lang.T("This account Ratio must be finite and > 0"));ratioDraft=null;Settings.Ratio=value;Changed();} }
        public double Target { get {return Settings.Target;} set {if(!RiskPolicy.Finite(value)||value<0)throw new ArgumentException(Lang.T("Daily target must be a finite amount >= 0 (0 = off)"));targetDraft=null;Settings.Target=value;} }
        public double Loss { get {return Settings.Loss;} set {if(!RiskPolicy.Finite(value)||value<0)throw new ArgumentException(Lang.T("Daily loss must be a finite amount >= 0 (0 = off)"));lossDraft=null;Settings.Loss=value;} }
        // Row-owned text drafts: what the user typed survives broad refreshes, filtering and row recycling, and a malformed
        // draft blocks commit/persist for this row. The accepted numeric value is never replaced by a half-parsed one.
        string targetDraft,lossDraft,ratioDraft,maxDraft;
        public string TargetText {get{return targetDraft!=null?targetDraft:Target.ToString("0.################",CultureInfo.InvariantCulture);}set{SetAmountText(value,true);}}
        public string LossText {get{return lossDraft!=null?lossDraft:Loss.ToString("0.################",CultureInfo.InvariantCulture);}set{SetAmountText(value,false);}}
        public bool HasDraftError {get{return targetDraft!=null||lossDraft!=null||ratioDraft!=null||maxDraft!=null;}}
        void SetAmountText(string text,bool target)
        {
            double v;
            if(BulkEdit.TryParseAmount(text,out v)){if(target)Target=v;else Loss=v;return;}
            if(target)targetDraft=text??"";else lossDraft=text??"";
            throw new ArgumentException((target?"Daily target":"Daily loss")+Lang.T(" must be a plain amount like 1000 (0 = off): no commas, signs or text"));
        }
        public int MaxContracts { get {return Settings.MaxContracts;} set {if(value<1)throw new ArgumentException(Lang.T("Max contracts must be a whole number >= 1"));maxDraft=null;Settings.MaxContracts=value;} }
        public string RatioText {get{return ratioDraft!=null?ratioDraft:Ratio.ToString("0.################",CultureInfo.InvariantCulture);}set{SetRatioText(value);}}
        public string MaxText {get{return maxDraft!=null?maxDraft:MaxContracts.ToString(CultureInfo.InvariantCulture);}set{SetMaxText(value);}}
        void SetRatioText(string text)
        {
            double v; string t=(text??"").Trim();
            if(t.Length>0&&double.TryParse(t,NumberStyles.AllowDecimalPoint|NumberStyles.AllowExponent,CultureInfo.InvariantCulture,out v)&&RiskPolicy.Finite(v)&&v>0){Ratio=v;return;}
            ratioDraft=text??"";
            throw new ArgumentException(Lang.T("Ratio must be a plain positive number like 1 or 0.5: no commas, signs or text"));
        }
        void SetMaxText(string text)
        {
            int v; string t=(text??"").Trim();
            if(t.Length>0&&int.TryParse(t,NumberStyles.None,CultureInfo.InvariantCulture,out v)&&v>=1){MaxContracts=v;return;}
            maxDraft=text??"";
            throw new ArgumentException(Lang.T("Max must be a whole number >= 1"));
        }
        public string TargetRemaining { get {return Target>0?Math.Max(0,Target-Pnl).ToString("N2"):Lang.T("Off");} }
        public string LossRemaining { get {return Loss>0?Math.Max(0,Loss+Pnl).ToString("N2"):Lang.T("Off");} }
        public string Preset { get {return Settings.Preset;} }
        // True when the row still carries the default contract cap and no firm template: a leader order larger than Max is skipped entirely.
        public bool MaxIsDefault {get{return (Preset==null||Preset.Length==0||Preset=="Custom")&&MaxContracts==1;}}
        public string ConsistencyAdvice {get{return RiskPolicy.ConsistencyAdvice(Settings);}}
        public event PropertyChangedEventHandler PropertyChanged;
        public void Changed() {var h=PropertyChanged;if(h!=null)h(this,new PropertyChangedEventArgs(""));}
    }
    // Local resources only. Never replace the host's theme or application styles.
    internal static class CopierTheme
    {
        static Brush ColorOf(string hex)
        {
            var brush=(SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            brush.Freeze();return brush;
        }
        internal static readonly Brush Canvas=ColorOf("#0B0D10"), Surface=ColorOf("#111419"), SurfaceRaised=ColorOf("#171B21"),
            Input=ColorOf("#0E1115"), Hover=ColorOf("#20262E"), Selected=ColorOf("#29251C"), Border=ColorOf("#303640"),
            TextPrimary=ColorOf("#F2F4F7"), TextSecondary=ColorOf("#ADB6C2"), TextMuted=ColorOf("#8994A3"),
            Gold=ColorOf("#E7BC67"), DarkInk=ColorOf("#12100B"), Emerald=ColorOf("#42D6A0"), Amber=ColorOf("#F0B451"),
            Crimson=ColorOf("#FF667A"), Neutral=ColorOf("#8792A2");
        internal static FontFamily Font { get { return new FontFamily(Lang.Current=="zh"?"Microsoft JhengHei UI":
            Lang.Current=="ja"?"Yu Gothic UI":Lang.Current=="ko"?"Malgun Gothic":"Segoe UI"); } }
        internal static readonly FontFamily Mono=new FontFamily("Consolas");
        internal static FrameworkElementFactory Node<T>(FrameworkElementFactory parent=null,string name=null)
        {
            var n=new FrameworkElementFactory(typeof(T));
            if(name!=null)n.Name=name;
            if(parent!=null)parent.AppendChild(n);
            return n;
        }
        static Binding Parent(string path)
        {return new Binding(path){RelativeSource=RelativeSource.TemplatedParent,Mode=BindingMode.OneWay};}
        static FrameworkElementFactory Frame()
        {
            var b=Node<Border>(null,"Frame");
            b.SetValue(System.Windows.Controls.Border.CornerRadiusProperty,new CornerRadius(4));
            b.SetBinding(System.Windows.Controls.Border.BackgroundProperty,Parent("Background"));
            b.SetBinding(System.Windows.Controls.Border.BorderBrushProperty,Parent("BorderBrush"));
            b.SetBinding(System.Windows.Controls.Border.BorderThicknessProperty,Parent("BorderThickness"));
            b.SetBinding(System.Windows.Controls.Border.PaddingProperty,Parent("Padding"));
            return b;
        }
        static FrameworkElementFactory Presenter(FrameworkElementFactory parent,string source="Content")
        {
            var c=Node<ContentPresenter>(parent);
            c.SetValue(ContentPresenter.ContentSourceProperty,source);
            c.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            return c;
        }
        static void When(ControlTemplate t,DependencyProperty p,object v,string name,DependencyProperty property,object value)
        {
            var trigger=new Trigger{Property=p,Value=v};
            trigger.Setters.Add(new Setter(property,value,name));t.Triggers.Add(trigger);
        }
        static Style Skin<T>(ResourceDictionary r,Brush bg,Thickness padding,FrameworkElementFactory root=null,bool stroke=false) where T:Control
        {
            var style=new Style(typeof(T));
            style.Setters.Add(new Setter(Control.BackgroundProperty,bg));
            style.Setters.Add(new Setter(Control.ForegroundProperty,TextPrimary));
            style.Setters.Add(new Setter(Control.BorderBrushProperty,Border));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty,new Thickness(stroke?1:0)));
            style.Setters.Add(new Setter(Control.PaddingProperty,padding));
            style.Setters.Add(new Setter(Control.FontFamilyProperty,Font));
            style.Setters.Add(new Setter(Control.FontSizeProperty,13d));
            var disabled=new Trigger{Property=UIElement.IsEnabledProperty,Value=false};
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty,0.52));style.Triggers.Add(disabled);
            if(root!=null)
            {
                var t=new ControlTemplate(typeof(T)){VisualTree=root};
                style.Setters.Add(new Setter(Control.TemplateProperty,t));
                if(root.Name=="Frame")
                {
                    When(t,UIElement.IsMouseOverProperty,true,"Frame",System.Windows.Controls.Border.BorderBrushProperty,TextMuted);
                    When(t,UIElement.IsKeyboardFocusWithinProperty,true,"Frame",System.Windows.Controls.Border.BorderBrushProperty,Gold);
                    When(t,Validation.HasErrorProperty,true,"Frame",System.Windows.Controls.Border.BorderBrushProperty,Crimson);
                }
            }
            r[typeof(T)]=style;return style;
        }
        static ControlTemplate Template(Style s)
        {return (ControlTemplate)((Setter)s.Setters[s.Setters.Count-1]).Value;}
        static void Item<T>(ResourceDictionary r,string source,DependencyProperty selected,Brush bg,Thickness pad) where T:Control
        {
            var b=Frame();Presenter(b,source);
            var t=Template(Skin<T>(r,bg,pad,b));
            When(t,UIElement.IsMouseOverProperty,true,"Frame",System.Windows.Controls.Border.BackgroundProperty,Hover);
            if(selected!=null)When(t,selected,true,"Frame",System.Windows.Controls.Border.BackgroundProperty,Selected);
        }
        static void Choice<T>(ResourceDictionary r,bool round) where T:ToggleButton
        {
            var panel=Node<StackPanel>();panel.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
            var box=Node<Border>(panel,"Box");
            box.SetValue(FrameworkElement.WidthProperty,17d);box.SetValue(FrameworkElement.HeightProperty,17d);
            box.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            box.SetValue(System.Windows.Controls.Border.BackgroundProperty,Input);
            box.SetValue(System.Windows.Controls.Border.BorderBrushProperty,Neutral);
            box.SetValue(System.Windows.Controls.Border.BorderThicknessProperty,new Thickness(1));
            box.SetValue(System.Windows.Controls.Border.CornerRadiusProperty,new CornerRadius(round?9:3));
            var mark=Node<TextBlock>(box,"Mark");
            mark.SetValue(TextBlock.TextProperty,round?"●":"✓");
            mark.SetValue(TextBlock.FontFamilyProperty,new FontFamily("Segoe UI Symbol"));
            mark.SetValue(TextBlock.FontSizeProperty,12d);mark.SetValue(TextBlock.ForegroundProperty,DarkInk);
            mark.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
            mark.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            mark.SetValue(UIElement.VisibilityProperty,Visibility.Hidden);
            Presenter(panel).SetBinding(FrameworkElement.MarginProperty,Parent("Padding"));
            var t=Template(Skin<T>(r,Brushes.Transparent,new Thickness(6,0,0,0),panel));
            When(t,ToggleButton.IsCheckedProperty,true,"Box",System.Windows.Controls.Border.BackgroundProperty,Gold);
            When(t,ToggleButton.IsCheckedProperty,true,"Mark",UIElement.VisibilityProperty,Visibility.Visible);
            When(t,UIElement.IsMouseOverProperty,true,"Box",System.Windows.Controls.Border.BorderBrushProperty,Gold);
            When(t,UIElement.IsKeyboardFocusedProperty,true,"Box",System.Windows.Controls.Border.BorderBrushProperty,Gold);
        }
        static void Combo(ResourceDictionary r)
        {
            var grid=Node<Grid>();
            var toggle=Node<ToggleButton>(grid);
            toggle.SetValue(UIElement.FocusableProperty,false);
            toggle.SetValue(ButtonBase.ClickModeProperty,ClickMode.Press);
            toggle.SetBinding(ToggleButton.IsCheckedProperty,new Binding("IsDropDownOpen"){RelativeSource=RelativeSource.TemplatedParent,Mode=BindingMode.TwoWay});
            var face=Frame();var arrow=Node<TextBlock>(face);
            arrow.SetValue(TextBlock.TextProperty,"▾");arrow.SetValue(TextBlock.ForegroundProperty,Gold);
            arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Right);
            arrow.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            var t=new ControlTemplate(typeof(ToggleButton)){VisualTree=face};
            When(t,UIElement.IsMouseOverProperty,true,"Frame",System.Windows.Controls.Border.BorderBrushProperty,Gold);
            When(t,ToggleButton.IsCheckedProperty,true,"Frame",System.Windows.Controls.Border.BorderBrushProperty,Gold);
            toggle.SetValue(Control.TemplateProperty,t);
            toggle.SetValue(Control.BackgroundProperty,Input);toggle.SetValue(Control.BorderBrushProperty,Border);
            toggle.SetValue(Control.BorderThicknessProperty,new Thickness(1));toggle.SetValue(Control.PaddingProperty,new Thickness(8,0,8,0));
            var selection=Node<ContentPresenter>(grid);
            selection.SetBinding(ContentPresenter.ContentProperty,Parent("SelectionBoxItem"));
            selection.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            selection.SetValue(UIElement.IsHitTestVisibleProperty,false);
            selection.SetValue(FrameworkElement.MarginProperty,new Thickness(8,0,24,0));
            var popup=Node<Popup>(grid,"PART_Popup");
            popup.SetBinding(Popup.IsOpenProperty,Parent("IsDropDownOpen"));
            popup.SetValue(Popup.PlacementProperty,PlacementMode.Bottom);
            popup.SetBinding(Popup.PlacementTargetProperty,Parent("."));
            var body=Node<Border>(popup);
            body.SetBinding(FrameworkElement.MinWidthProperty,Parent("ActualWidth"));
            body.SetBinding(FrameworkElement.MaxHeightProperty,Parent("MaxDropDownHeight"));
            body.SetValue(System.Windows.Controls.Border.BackgroundProperty,SurfaceRaised);
            body.SetValue(System.Windows.Controls.Border.BorderBrushProperty,Border);
            body.SetValue(System.Windows.Controls.Border.BorderThicknessProperty,new Thickness(1));
            var scroll=Node<ScrollViewer>(body);scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty,ScrollBarVisibility.Auto);
            Node<ItemsPresenter>(scroll);
            Skin<ComboBox>(r,Input,new Thickness(),grid);
            Item<ComboBoxItem>(r,"Content",ComboBoxItem.IsSelectedProperty,SurfaceRaised,new Thickness(9,7,9,7));
        }
        public sealed class ScrollTrack : Track
        {
            public ScrollTrack()
            {
                var grip=Node<Border>();grip.SetValue(System.Windows.Controls.Border.BackgroundProperty,Border);
                grip.SetValue(System.Windows.Controls.Border.CornerRadiusProperty,new CornerRadius(5));
                grip.SetValue(FrameworkElement.MarginProperty,new Thickness(2));
                Thumb=new Thumb{Template=new ControlTemplate(typeof(Thumb)){VisualTree=grip}};
                var hit=Node<Border>();hit.SetValue(System.Windows.Controls.Border.BackgroundProperty,Brushes.Transparent);
                var empty=new ControlTemplate(typeof(RepeatButton)){VisualTree=hit};
                DecreaseRepeatButton=new RepeatButton{Template=empty};
                IncreaseRepeatButton=new RepeatButton{Template=empty};
                Loaded+=(s,e)=>{
                    bool h=Orientation==Orientation.Horizontal;
                    DecreaseRepeatButton.Command=h?ScrollBar.PageLeftCommand:ScrollBar.PageUpCommand;
                    IncreaseRepeatButton.Command=h?ScrollBar.PageRightCommand:ScrollBar.PageDownCommand;
                };
            }
        }
        static void Scroll(ResourceDictionary r)
        {
            var track=Node<ScrollTrack>(null,"PART_Track");
            track.SetBinding(Track.OrientationProperty,Parent("Orientation"));
            track.SetValue(Track.IsDirectionReversedProperty,true);
            var style=Skin<ScrollBar>(r,Surface,new Thickness(),track);
            var template=Template(style);
            style.Setters.Add(new Setter(FrameworkElement.WidthProperty,13d));
            var horizontal=new Trigger{Property=ScrollBar.OrientationProperty,Value=Orientation.Horizontal};
            horizontal.Setters.Add(new Setter(FrameworkElement.WidthProperty,double.NaN));
            horizontal.Setters.Add(new Setter(FrameworkElement.HeightProperty,13d));style.Triggers.Add(horizontal);
            When(template,ScrollBar.OrientationProperty,Orientation.Horizontal,"PART_Track",Track.IsDirectionReversedProperty,false);
        }
        internal static void Apply(FrameworkElement root)
        {
            root.UseLayoutRounding=true;root.SnapsToDevicePixels=true;
            root.SetValue(TextElement.FontFamilyProperty,Font);root.SetValue(TextElement.ForegroundProperty,TextPrimary);
            root.SetValue(TextElement.FontSizeProperty,13d);
            var r=root.Resources;
            r[SystemColors.WindowBrushKey]=Input;r[SystemColors.ControlBrushKey]=Surface;
            r[SystemColors.WindowTextBrushKey]=TextPrimary;r[SystemColors.ControlTextBrushKey]=TextPrimary;
            r[SystemColors.HighlightBrushKey]=Selected;r[SystemColors.HighlightTextBrushKey]=TextPrimary;
            var pad=new Thickness(9,4,9,4);
            var frame=Frame();Presenter(frame).SetBinding(FrameworkElement.HorizontalAlignmentProperty,Parent("HorizontalContentAlignment"));
            var button=Template(Skin<Button>(r,SurfaceRaised,pad,frame,true));
            When(button,ButtonBase.IsPressedProperty,true,"Frame",UIElement.OpacityProperty,0.75);
            frame=Frame();Node<ScrollViewer>(frame,"PART_ContentHost");
            var text=Skin<TextBox>(r,Input,new Thickness(8,4,8,4),frame,true);
            text.Setters.Add(new Setter(TextBoxBase.CaretBrushProperty,Gold));
            text.Setters.Add(new Setter(TextBoxBase.SelectionBrushProperty,Gold));
            Choice<CheckBox>(r,false);Choice<RadioButton>(r,true);Combo(r);Scroll(r);
            Skin<ListBox>(r,Input,new Thickness(2));
            Item<ListBoxItem>(r,"Content",ListBoxItem.IsSelectedProperty,Input,new Thickness(8,8,8,8));
            Skin<DataGrid>(r,Surface,new Thickness());
            Item<DataGridColumnHeader>(r,"Content",null,SurfaceRaised,new Thickness(6,5,6,5));
            frame=Frame();Presenter(frame);
            var cell=Skin<DataGridCell>(r,Brushes.Transparent,new Thickness(5,0,5,0),frame);
            cell.Setters.Add(new Setter(Control.ForegroundProperty,new Binding("Foreground"){RelativeSource=new RelativeSource(RelativeSourceMode.FindAncestor,typeof(DataGridRow),1)}));
            frame=Frame();Node<DataGridCellsPresenter>(frame);
            var row=Template(Skin<DataGridRow>(r,Surface,new Thickness(),frame));
            When(row,UIElement.IsMouseOverProperty,true,"Frame",System.Windows.Controls.Border.BackgroundProperty,Hover);
            When(row,DataGridRow.IsSelectedProperty,true,"Frame",System.Windows.Controls.Border.BackgroundProperty,Selected);
            var tabs=Node<DockPanel>();var strip=Node<TabPanel>(tabs);
            strip.SetValue(DockPanel.DockProperty,Dock.Top);strip.SetValue(Panel.IsItemsHostProperty,true);
            var page=Node<ContentPresenter>(tabs,"PART_SelectedContentHost");page.SetValue(ContentPresenter.ContentSourceProperty,"SelectedContent");
            Skin<TabControl>(r,Canvas,new Thickness(),tabs);
            Item<TabItem>(r,"Header",TabItem.IsSelectedProperty,Canvas,new Thickness(18,9,18,9));
            var tab=(Style)r[typeof(TabItem)];var active=new Trigger{Property=TabItem.IsSelectedProperty,Value=true};
            active.Setters.Add(new Setter(Control.ForegroundProperty,Gold));tab.Triggers.Add(active);
            frame=Frame();Node<ItemsPresenter>(Node<ScrollViewer>(frame));
            Skin<ContextMenu>(r,SurfaceRaised,new Thickness(4),frame,true);
            Item<MenuItem>(r,"Header",MenuItem.IsHighlightedProperty,SurfaceRaised,pad);
            frame=Frame();Presenter(frame);
            var tip=Skin<ToolTip>(r,SurfaceRaised,pad,frame,true);
            tip.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty,520d));
        }
    }

    internal static class ControlFactory
    {
        internal static T Identify<T>(T element,string key) where T:FrameworkElement
        {
            System.Windows.Automation.AutomationProperties.SetAutomationId(element,key);
            System.Windows.Automation.AutomationProperties.SetName(element,Lang.T(key));return element;
        }
        internal static TextBlock Text(string value,Brush ink=null,double size=13,bool number=false)
        {
            return new TextBlock{Text=value,Foreground=ink??CopierTheme.TextPrimary,FontSize=size,
                FontFamily=number?CopierTheme.Mono:CopierTheme.Font,TextWrapping=TextWrapping.Wrap,
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,3,0,3)};
        }
        internal static Button Button(string key,Action action,bool primary=false,bool danger=false)
        {
            var b=Identify(new Button{Content=Lang.T(key),HorizontalContentAlignment=HorizontalAlignment.Center,
                Background=primary?CopierTheme.Gold:CopierTheme.SurfaceRaised,
                Foreground=primary?CopierTheme.DarkInk:danger?CopierTheme.Crimson:CopierTheme.TextPrimary,
                MinHeight=34,Margin=new Thickness(0,3,6,3)},key);
            b.Click+=(s,e)=>action();return b;
        }
        internal static CheckBox Check(string key,bool on=false)
        {return Identify(new CheckBox{Content=Lang.T(key),IsChecked=on,MinHeight=28,VerticalContentAlignment=VerticalAlignment.Center,Margin=new Thickness(0,5,12,5)},key);}
        internal static TextBox Input(string key,string value="",double width=172)
        {
            var box=Identify(new TextBox{Text=value,Width=width,MinHeight=32,VerticalContentAlignment=VerticalAlignment.Center,
                Margin=new Thickness(0,4,8,4),ToolTip=Lang.T(key)},key);
            // WPF creates a system-colored edit menu outside the logical tree unless supplied explicitly.
            var menu=new ContextMenu();box.ContextMenu=menu;
            menu.Opened+=(s,e)=>{
                if(menu.Items.Count>0)return;
                CopierTheme.Apply(menu);
                foreach(var command in new[]{System.Windows.Input.ApplicationCommands.Cut,System.Windows.Input.ApplicationCommands.Copy,
                    System.Windows.Input.ApplicationCommands.Paste,System.Windows.Input.ApplicationCommands.SelectAll})
                    menu.Items.Add(new MenuItem{Header=Lang.T(command==System.Windows.Input.ApplicationCommands.Copy?"Copy text":
                        command==System.Windows.Input.ApplicationCommands.SelectAll?"Select All":command.Name),Command=command,CommandTarget=box});
            };
            return box;
        }
        internal static ComboBox Combo(string key,IEnumerable<string> options,double width=174)
        {return Identify(new ComboBox{ItemsSource=options.ToArray(),Width=width,SelectedIndex=0,MinHeight=32,MaxDropDownHeight=300,Margin=new Thickness(0,4,8,4)},key);}
        internal static WrapPanel Wrap(params UIElement[] elements)
        {var panel=new WrapPanel();foreach(var e in elements)panel.Children.Add(e);return panel;}
        internal static StackPanel Stack(params UIElement[] elements)
        {var panel=new StackPanel();foreach(var e in elements)panel.Children.Add(e);return panel;}
        internal static DockPanel Fill(UIElement body,UIElement top=null,UIElement bottom=null,UIElement left=null,UIElement right=null)
        {
            var d=new DockPanel();
            Action<UIElement,Dock> add=(e,side)=>{if(e!=null){DockPanel.SetDock(e,side);d.Children.Add(e);}};
            add(top,Dock.Top);add(bottom,Dock.Bottom);add(left,Dock.Left);add(right,Dock.Right);d.Children.Add(body);return d;
        }
        internal static Border Card(UIElement child,int pad=12)
        {return new Border{Background=CopierTheme.Surface,BorderBrush=CopierTheme.Border,BorderThickness=new Thickness(1),
            CornerRadius=new CornerRadius(6),Padding=new Thickness(pad),Child=child,Margin=new Thickness(0,4,6,4)};}
        internal static ScrollViewer Scroll(UIElement body)
        {return new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};}
        internal static DockPanel Field(string label,FrameworkElement control)
        {
            var title=Text(Lang.T(label),CopierTheme.TextSecondary);title.Width=202;
            control.HorizontalAlignment=HorizontalAlignment.Left;return Fill(control,null,null,title);
        }
        internal static TextBlock Heading(string key)
        {
            var t=Text(Lang.T(key),CopierTheme.Gold,15);t.FontWeight=FontWeights.SemiBold;t.Margin=new Thickness(0,12,0,6);return t;
        }
        internal static ContextMenu Menu(Button owner)
        {
            var menu=new ContextMenu{PlacementTarget=owner,Placement=PlacementMode.Bottom,MaxHeight=440};
            CopierTheme.Apply(menu);return menu;
        }
        internal static void Add(ContextMenu menu,string caption,Action action)
        {
            var item=new MenuItem{Header=caption,IsEnabled=action!=null,Foreground=action==null?CopierTheme.Gold:CopierTheme.TextPrimary};
            if(action!=null)item.Click+=(s,e)=>action();menu.Items.Add(item);
        }
    }
    // Each form owns its controls and reads into an isolated clone on every preview.
    internal sealed class SettingsForm
    {
        static readonly Dictionary<string,string> Labels=new Dictionary<string,string>{
            {"SizingMode","Sizing Mode"},{"Ratio","Ratio"},{"FixedQuantity","Fixed Qty"},{"RoundingMode","Rounding"},
            {"MaxContracts","Max Contracts"},{"CapBehavior","Cap Behavior"},{"CopyAtm","Mirror TP/SL"},
            {"AutoRefollow","Auto Re-follow"},{"Target","Daily Target"},{"Loss","Daily Loss"},
            {"FlatOnLimit","Flat on Limit"},{"Group","Group"},{"Alias","Alias"},{"Floor","Equity Floor"},
            {"TrailDistance","Local Trailing DD · distance"},{"Consistency","Consistency (%)"},
            {"BestDay","Best Day"},{"TotalProfit","Total Profit"}};
        static readonly Dictionary<string,string[]> Options=new Dictionary<string,string[]>{
            {"SizingMode",new[]{"Ratio","Fixed"}},{"RoundingMode",new[]{"Floor","Nearest","Ceiling"}},{"CapBehavior",new[]{"Clamp","Skip"}}};
        internal static readonly string[] CopyFields={"SizingMode","Ratio","FixedQuantity","RoundingMode","MaxContracts","CapBehavior","CopyAtm","AutoRefollow"};
        internal static readonly string[] BulkFields=CopyFields.Concat(new[]{"Target","Loss","FlatOnLimit","Group"}).ToArray();
        internal static readonly string[] RiskFields={"Target","Loss","FlatOnLimit","Floor","TrailDistance","Consistency","BestDay","TotalProfit"};
        internal readonly Dictionary<string,Control> Inputs=new Dictionary<string,Control>();
        internal readonly Dictionary<string,CheckBox> Gates=new Dictionary<string,CheckBox>();
        internal readonly TextBlock Preview=Text("",CopierTheme.Gold,15);
        internal readonly StackPanel Body=new StackPanel();
        internal Action Changed;
        readonly bool bulk;
        readonly RiskSettings basis;
        internal SettingsForm(RiskSettings initial,string[] fields,bool batch=false)
        {
            basis=initial.Clone();bulk=batch;
            foreach(string key in fields)
            {
                string label=Labels[key];var field=typeof(RiskSettings).GetField(key);
                Control input;
                if(Options.ContainsKey(key))
                {
                    var c=Combo(label,Options[key].Select(x=>Lang.T(x)),190);
                    c.SelectionChanged+=(s,e)=>Update();input=c;
                }
                else if(field.FieldType==typeof(bool))
                {
                    var c=Check("On");c.Click+=(s,e)=>Update();input=c;
                }
                else
                {
                    var box=Input(label,"",190);box.TextChanged+=(s,e)=>Update();input=box;
                }
                Inputs[key]=input;
                if(bulk||new[]{"Target","Loss","Floor","TrailDistance","Consistency"}.Contains(key))
                {
                    var gate=Check(label);gate.Width=242;
                    gate.Click+=(s,e)=>Update();Gates[key]=gate;
                    Body.Children.Add(Wrap(gate,input));
                }
                else Body.Children.Add(Field(label,input));
            }
            Load(initial);Update();
        }
        bool loading;
        internal void Load(RiskSettings value)
        {
            loading=true;
            foreach(var pair in Inputs)
            {
                string key=pair.Key;var field=typeof(RiskSettings).GetField(key);
                object raw=field.GetValue(value);
                if(Options.ContainsKey(key))((ComboBox)pair.Value).SelectedIndex=Array.IndexOf(Options[key],(string)raw);
                else if(pair.Value is CheckBox)((CheckBox)pair.Value).IsChecked=(bool)raw;
                else ((TextBox)pair.Value).Text=SettingsStore.FieldText(raw);
                if(!bulk&&Gates.ContainsKey(key))Gates[key].IsChecked=key=="TrailDistance"?value.LocalTrail:(double)raw>0;
            }
            loading=false;Update();
        }
        internal string[] CheckedFields {get{return Gates.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToArray();}}
        internal RiskSettings Read()
        {
            var value=basis.Clone();
            foreach(var pair in Inputs)
            {
                string key=pair.Key;var field=typeof(RiskSettings).GetField(key);
                if(Gates.ContainsKey(key)&&Gates[key].IsChecked!=true)
                {
                    if(!bulk){if(key=="TrailDistance")value.LocalTrail=false;else field.SetValue(value,0d);}
                    continue;
                }
                if(Options.ContainsKey(key))field.SetValue(value,Options[key][((ComboBox)pair.Value).SelectedIndex]);
                else if(pair.Value is CheckBox)field.SetValue(value,((CheckBox)pair.Value).IsChecked==true);
                else
                {
                    var raw=((TextBox)pair.Value).Text.Trim();
                    object number=SettingsStore.FieldValue(raw,field.FieldType);
                    if(!bulk&&Gates.ContainsKey(key)&&(double)number<=0)throw new FormatException();
                    field.SetValue(value,number);
                }
                if(key=="TrailDistance")value.LocalTrail=true;
            }
            if(!value.Valid()||value.LocalTrail&&value.TrailDistance<=0)throw new FormatException();
            return value;
        }
        internal bool TryRead(out RiskSettings value)
        {
            try{value=Read();return true;}
            catch(FormatException){}catch(OverflowException){}
            value=null;return false;
        }
        internal void Update()
        {
            if(loading)return;
            foreach(var gate in Gates)Inputs[gate.Key].IsEnabled=gate.Value.IsChecked==true;
            RiskSettings value;
            bool ok=TryRead(out value);
            Preview.Foreground=ok?CopierTheme.Gold:CopierTheme.Crimson;
            Preview.Text=ok?Lang.F("Leader 1 / 2 / 5 → Follower {0}",string.Join(" / ",new[]{1,2,5}.Select(n=>SizingPolicy.PlanEntry(n,value).Quantity))):
                Lang.T("Check quantities and limits. Use a decimal point.");
            if(Changed!=null)Changed();
        }
    }

    internal class CopierDialog : Window
    {
        protected readonly Button CancelButton;
        protected CopierDialog(string key,double height)
        {
            Title=Lang.T(key);Identify(this,key);Background=CopierTheme.Canvas;Foreground=CopierTheme.TextPrimary;
            Width=Math.Min(730,SystemParameters.WorkArea.Width);Height=Math.Min(height,SystemParameters.WorkArea.Height);
            MinWidth=Math.Min(540,Width);MinHeight=Math.Min(360,Height);
            WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;
            CopierTheme.Apply(this);
            CancelButton=Button("Cancel",()=>Close());CancelButton.IsCancel=true;
        }
        protected void Layout(UIElement body,params UIElement[] actions)
        {
            var bar=Wrap(actions);bar.HorizontalAlignment=HorizontalAlignment.Right;
            var pane=Fill(body,null,bar);pane.Margin=new Thickness(18);Content=pane;
        }
        protected void Accept(){DialogResult=true;}
        protected static TabItem Page(string label,UIElement content)
        {return new TabItem{Header=Lang.T(label),Content=Scroll(Card(content))};}
    }
    internal sealed class ConfirmationDialog : CopierDialog
    {
        internal readonly CheckBox IncludeLeader;
        internal ConfirmationDialog(string text,string leader=null,bool danger=false,bool notice=false):base("Confirm",440)
        {
            var body=Stack(Heading("KINFX / Trade Copier"),Text(text));
            IncludeLeader=Check("Include leader");IncludeLeader.Content=Lang.T("Include leader")+" · "+leader;
            if(leader!=null)body.Children.Add(IncludeLeader);
            if(notice)Layout(Scroll(body),Button("Close",()=>Close()));
            else Layout(Scroll(body),CancelButton,Button(danger?"Flatten":"Confirm",Accept,!danger,danger));
        }
    }
    internal sealed class AccountEditorDialog : CopierDialog
    {
        internal readonly SettingsForm Copy,Risk,General;
        internal readonly TabControl Tabs=new TabControl();
        internal RiskSettings Result;
        internal string StateAction;
        internal AccountEditorDialog(AccountRow row):base("Edit Account",700)
        {
            General=new SettingsForm(row.Settings,new[]{"Alias","Group"});
            Copy=new SettingsForm(row.Settings,SettingsForm.CopyFields);
            Risk=new SettingsForm(row.Settings,SettingsForm.RiskFields);
            Tabs.Items.Add(Page("General",Stack(Heading("Account"),Text(row.Name),Text(row.CurrencyCode),General.Body)));
            Tabs.Items.Add(Page("Copy",Stack(Copy.Body,Text(Lang.T("Market exits still follow when Mirror TP/SL is off."),CopierTheme.TextSecondary))));
            Tabs.Items.Add(Page("Risk",Stack(Text(Lang.T("Amounts use the account currency. Consistency is advisory.")),Risk.Body)));
            var reset=Button("Reset Baseline",()=>{StateAction="reset";Accept();});
            var unlock=Button("Unlock",()=>{StateAction="unlock";Accept();});unlock.IsEnabled=row.Latch.Locked&&!row.FlattenPending;
            Tabs.Items.Add(Page("State",Stack(Heading("Runtime State"),Text(row.RuntimeSummary),Wrap(reset,unlock))));
            var error=Text("",CopierTheme.Crimson);
            var save=Button("Save Changes",()=>{
                RiskSettings general,copy,risk;
                if(!General.TryRead(out general)||!Copy.TryRead(out copy)||!Risk.TryRead(out risk))
                {error.Text=Lang.T("Check quantities and limits. Use a decimal point.");return;}
                Result=copy.ApplyTo(risk);Result.Alias=general.Alias;Result.Group=general.Group;Accept();
            },true);
            Layout(Fill(Tabs,null,Stack(Copy.Preview,error)),CancelButton,save);
        }
    }
    internal sealed class BulkApplyDialog : CopierDialog
    {
        internal readonly SettingsForm Form;
        internal readonly TextBlock Summary=Text("");
        internal readonly Button Apply;
        internal RiskSettings[] Results;
        internal BulkApplyDialog(AccountRow[] rows,AccountRow leader):base("Bulk Apply",760)
        {
            Form=new SettingsForm(new RiskSettings(),SettingsForm.BulkFields,true);
            var copy=Button("Copy from Leader",()=>Form.Load(leader.Settings));copy.IsEnabled=leader!=null;
            Apply=Button("Apply Changes",()=>{Results=Build(rows);Accept();},true);
            Form.Changed=()=>{
                RiskSettings value;
                Apply.IsEnabled=Form.CheckedFields.Length>0&&Form.TryRead(out value);
                int count=0;
                if(Apply.IsEnabled)
                {
                    var next=Build(rows);
                    count=rows.Where((r,i)=>Form.CheckedFields.Any(k=>{
                        var f=typeof(RiskSettings).GetField(k);return !object.Equals(f.GetValue(next[i]),f.GetValue(r.Settings));
                    })).Count();
                }
                Summary.Text=Lang.F("{0} accounts will change · 0 identities or risk histories overwritten",count);
                Apply.IsEnabled=Apply.IsEnabled&&count>0;
            };
            Form.Update();
            Layout(Fill(Scroll(Card(Form.Body)),Stack(Text(string.Join(", ",rows.Select(r=>r.DisplayName))),copy),
                Stack(Form.Preview,Summary)),CancelButton,Apply);
        }
        internal RiskSettings[] Build(AccountRow[] rows)
        {
            var source=Form.Read();var keys=Form.CheckedFields;
            return rows.Select(r=>BulkEdit.Patch(r.Settings,source,keys)).ToArray();
        }
    }
    internal sealed class ReconciliationDialog : CopierDialog
    {
        internal bool Verified;
        internal ReconciliationDialog(ReconciliationItem item):base("Reconcile",620)
        {
            var body=Stack(Heading("Lock / Reconciliation"));
            Action<string,object> add=(key,value)=>body.Children.Add(Field(key,Text(Convert.ToString(value,CultureInfo.InvariantCulture))));
            add("Request ID",item.RequestId);add("Account",item.AccountKey);add("Instrument",item.InstrumentKey);
            add("Connection",Lang.T(item.Connected?"Connected":"Disconnected"));
            add("Provider Position",item.Position);add("Copier Owned Qty",item.Owned);add("Working Orders",item.WorkingOrders);
            add("In-Flight Provider Calls",item.ProviderCalls);add("Pending Callbacks",item.PendingCallbacks);
            add("State",Lang.T(item.State.ToString()));add("Reason",Lang.Show(item.Reason));
            body.Children.Add(Text(Lang.T("Check the provider first. Abandoning a request does not cancel orders or flatten positions."),CopierTheme.Amber));
            var confirm=Button("Confirm Verified Flat",()=>{Verified=true;Accept();},true);
            var abandon=Button("Abandon Flatten",()=>{Verified=false;Accept();},false,true);
            abandon.IsEnabled=item.ProviderCalls==0&&item.PendingCallbacks==0;
            confirm.IsEnabled=abandon.IsEnabled&&item.Connected&&item.Position==0&&item.WorkingOrders==0;
            CancelButton.Content=Lang.T("Close");Layout(Scroll(Card(body)),CancelButton,abandon,confirm);
        }
    }
    public sealed class DashboardView : Grid
    {
        internal static readonly Brush Bad=CopierTheme.Crimson,Warn=CopierTheme.Amber,Good=CopierTheme.Emerald,
            Off=CopierTheme.Neutral,Muted=CopierTheme.TextMuted,Ink=CopierTheme.TextPrimary,Gold=CopierTheme.Gold;
        internal readonly ObservableCollection<AccountRow> Rows=new ObservableCollection<AccountRow>();
        readonly ListCollectionView monitor,accounts;
        internal readonly DataGrid AccountGrid=Table(), LogGrid=Table();
        internal readonly ListBox AccountList=new ListBox{SelectionMode=SelectionMode.Extended,DisplayMemberPath="DisplayName",Width=218,Height=460};
        internal readonly TabControl Sections=new TabControl();
        internal readonly ComboBox LeaderBox=Combo("Leader",new string[0],178),LanguageBox=Combo("Language",Lang.Names,148);
        internal readonly TextBox InstrumentBox=Input("Instrument","",112),Search=Input("Search","",142),AccountSearch=Input("Search accounts","",202);
        internal readonly CheckBox DryRunBox=Check("Dry Run"),DayDry=Check("Dry Run");
        internal readonly TextBlock Feedback=Text("",Warn,12);
        internal readonly TextBlock StatusText=Text(""),DryPill=Text(Lang.T("Dry Run"),Gold),Footer=Text("",Muted,14,true);
        internal readonly TextBlock ActiveValue=Text("",Gold,23,true),PausedValue=Text("",Warn,23,true),
            LotsValue=Text("",Ink,23,true),PnlValue=Text("",Ink,23,true),Selection=Text("",Muted);
        internal readonly Button StartButton,PauseButton,StopButton,RefreshButton,IssuesButton,FlatSelected,FlatFollowers,RefollowButton,Picker,UseFront,ColumnsButton;
        readonly Border drawer;
        readonly StackPanel issueList=new StackPanel();
        readonly List<Button> editButtons=new List<Button>();
        internal SessionSnapshot Session=new SessionSnapshot();
        internal bool StartPending;
        internal AccountRow[] OfflineLocks=new AccountRow[0];
        internal Action<string> Command;
        internal Action<AccountRow,bool> PauseRow,FollowRow;
        internal Action<AccountRow> RowSettings,FlatRow,UnlockRow;
        internal Action<ReconciliationItem> Reconcile;
        internal Action<AccountRow[],bool> EditRows;
        internal Func<string,bool> LanguageChanging;
        internal Action InstrumentPicked,ExportLog,ClearQueue;
        internal Func<string[]> RecentRoots;
        internal Action<HashSet<string>> ColumnsChanged;
        internal Action<string,bool> AskChanged;
        internal Action<NotifyPrefs.Settings> NotifyTest;
        internal bool ShowCurrency=true;
        readonly bool demo;
        static DataGrid Table()
        {
            return new DataGrid{AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,
                CanUserReorderColumns=false,CanUserResizeColumns=false,CanUserSortColumns=false,CanUserResizeRows=false,
                HeadersVisibility=DataGridHeadersVisibility.Column,SelectionMode=DataGridSelectionMode.Extended,
                SelectionUnit=DataGridSelectionUnit.FullRow,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush=CopierTheme.Border,Background=CopierTheme.Surface,RowBackground=CopierTheme.Surface,
                RowHeight=38,ColumnHeaderHeight=34,BorderThickness=new Thickness(),EnableColumnVirtualization=false};
        }
        void Send(string c){if(demo)return;if(Command!=null)Command(c);}
        Button ActionButton(string key,string cmd,bool primary=false,bool danger=false)
        {return Button(key,()=>Send(cmd),primary,danger);}
        Button EditButton(string key,Action action)
        {var b=Button(key,()=>{if(!demo&&!Session.Attached)action();});editButtons.Add(b);return b;}
        static Border Pill(TextBlock t)
        {return new Border{Child=t,Background=CopierTheme.SurfaceRaised,CornerRadius=new CornerRadius(13),
            Padding=new Thickness(12,1,12,1),VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(6,0,6,0)};}
        internal DashboardView(bool demoMode)
        {
            demo=demoMode;Background=CopierTheme.Canvas;CopierTheme.Apply(this);
            monitor=new ListCollectionView(Rows);accounts=new ListCollectionView(Rows);
            Rows.CollectionChanged+=(s,e)=>{
                issueKey=null;
                if(e.NewItems!=null)foreach(AccountRow row in e.NewItems)
                {
                    row.ShowCurrency=ShowCurrency;
                    row.FollowRequested+=(r,on)=>{if(!demo&&FollowRow!=null)FollowRow(r,on);UpdateCards();};
                }
            };
            LanguageBox.SelectedIndex=Array.IndexOf(Lang.Codes,Lang.Current);
            LanguageBox.SelectionChanged+=(s,e)=>{
                int i=LanguageBox.SelectedIndex;
                if(i>=0&&Lang.Codes[i]!=Lang.Current&&(LanguageChanging==null||!LanguageChanging(Lang.Codes[i])))
                    LanguageBox.SelectedIndex=Array.IndexOf(Lang.Codes,Lang.Current);
            };
            var brand=Text("KINFX",Gold,19);brand.FontWeight=FontWeights.Bold;
            var title=Text("  /  Trade Copier   ",Ink,16);
            var status=Pill(StatusText);var dry=Pill(DryPill);
            IssuesButton=Button("Issues",ToggleIssues);
            var header=Fill(Wrap(brand,title,status,dry),null,null,null,Wrap(IssuesButton,LanguageBox));
            StartButton=ActionButton("▶ Start Copying","start",true);
            PauseButton=Button("⏸ Pause Entries",()=>Send(Session.CanResume?"resume":"pause"));
            StopButton=ActionButton("■ Stop","stop");RefreshButton=ActionButton("↻ Refresh","refresh");
            Picker=Button("Pick ▾",Pick);UseFront=Button("Use",()=>Choose((string)UseFront.Tag));
            InstrumentBox.Text=ContractRoll.Front("MES",InstrumentCatalog.Now())??"MES";
            InstrumentBox.TextChanged+=(s,e)=>RollHint();
            DayDry.SetBinding(ToggleButton.IsCheckedProperty,new Binding("IsChecked"){Source=DryRunBox,Mode=BindingMode.TwoWay});
            DryRunBox.Checked+=(s,e)=>UpdateCards();DryRunBox.Unchecked+=(s,e)=>UpdateCards();
            var controls=Wrap(StartButton,PauseButton,StopButton,RefreshButton);
            controls.VerticalAlignment=VerticalAlignment.Center;
            var strip=Fill(Wrap(Wrap(Text(Lang.T("Leader")+"  ",Muted),LeaderBox),
                Wrap(Text(Lang.T("Instrument")+"  ",Muted),InstrumentBox,Picker,UseFront),DryRunBox),null,null,null,controls);
            ColumnsButton=Button("Columns ▾",OpenColumns);
            FlatSelected=ActionButton("Flatten Selected","flattenSelected",false,true);
            FlatFollowers=ActionButton("Flatten Followers","flattenManaged",false,true);
            RefollowButton=ActionButton("Re-follow Closed","refollow");
            Sections.Items.Add(new TabItem{Header=Lang.T("Monitor"),Content=MonitorPage()});
            Sections.Items.Add(new TabItem{Header=Lang.T("Settings"),Content=SettingsPage()});
            Sections.Items.Add(new TabItem{Header=Lang.T("Logs"),Content=LogsPage()});
            var body=Fill(Sections,Stack(header,Card(strip,6)),Stack(Feedback,Fill(Selection,null,null,null,Footer)));
            body.Margin=new Thickness(14,6,8,6);Children.Add(body);
            drawer=Card(Fill(Scroll(issueList),Fill(Heading("Issues & Reconciliation"),null,null,null,Button("Close",ToggleIssues)),
                ActionButton("Unlock All Eligible","unlockAll")),14);
            drawer.Width=408;drawer.HorizontalAlignment=HorizontalAlignment.Right;
            drawer.Margin=new Thickness(0,54,12,12);drawer.Visibility=Visibility.Collapsed;Children.Add(drawer);
            PreviewKeyDown+=(s,e)=>{
                if(e.Key==System.Windows.Input.Key.F&&(System.Windows.Input.Keyboard.Modifiers&System.Windows.Input.ModifierKeys.Control)!=0)
                {Sections.SelectedIndex=0;Search.Focus();Search.SelectAll();e.Handled=true;}
                if(e.Key==System.Windows.Input.Key.Escape)
                {
                    if(drawer.Visibility==Visibility.Visible)ToggleIssues();
                    else if(Sections.SelectedIndex==0)Search.Clear();
                    else if(Sections.SelectedIndex==2)LogSearch.Clear();
                    else AccountSearch.Clear();
                    e.Handled=true;
                }
            };
            ShowNotify(NotifyPrefs.Defaults());RollHint();UpdateCards();
        }
        public DashboardView():this(false){}
        void Pick()
        {
            var menu=Menu(Picker);
            foreach(var entry in InstrumentCatalog.Build(RecentRoots==null?null:RecentRoots()))
            {
                if(entry.Header)Add(menu,Lang.T(entry.Description),null);
                else Add(menu,entry.Front+"    "+Lang.T(entry.Description),()=>Choose(entry.Front));
            }
            menu.IsOpen=true;
        }
        void Choose(string text)
        {if(Session.Attached||string.IsNullOrEmpty(text))return;InstrumentBox.Text=text;if(InstrumentPicked!=null)InstrumentPicked();}
        void RollHint()
        {
            var root=InstrumentBox.Text.Trim().ToUpperInvariant().Split(' ')[0];
            string contract=ContractRoll.Front(root,InstrumentCatalog.Now());
            UseFront.Tag=contract;UseFront.Content=Lang.F("Use {0}",contract);
            UseFront.Visibility=contract!=null&&contract!=InstrumentBox.Text.Trim()?Visibility.Visible:Visibility.Collapsed;
        }
        readonly ComboBox filter=Combo("Status",new[]{"All","Active","Paused","Locked","Target"}.Select(k=>Lang.T(k)),121);
        readonly CheckBox group=Check("Group by Firm");
        static bool Matches(string value,string search)
        {return (value??"").IndexOf(search.Trim(),StringComparison.CurrentCultureIgnoreCase)>=0;}
        static bool MatchRow(AccountRow r,string search){return Matches(r.Name+" "+r.DisplayName+" "+r.Group,search);}
        bool FilterRow(object item)
        {
            var r=(AccountRow)item;if(!MatchRow(r,Search.Text))return false;
            switch(filter.SelectedIndex)
            {
                case 1:return r.StateLabel=="Copying";
                case 2:return r.Paused||r.SessionPaused&&r.Enabled;
                case 3:return r.Latch.Locked;
                case 4:return r.Latch.Reason=="Target hit"||r.Target>0&&r.Pnl>=r.Target;
                default:return true;
            }
        }
        internal bool IsVisibleRow(AccountRow row){return monitor.Contains(row);}
        internal AccountRow[] Highlighted(){return AccountGrid.SelectedItems.Cast<AccountRow>().Where(IsVisibleRow).ToArray();}
        internal AccountRow[] SelectedAccounts(){return AccountList.SelectedItems.Cast<AccountRow>().Where(r=>accounts.Contains(r)).ToArray();}
        internal void RefreshAccountViews()
        {
            var selected=SelectedAccounts();var highlighted=Highlighted();
            monitor.Refresh();accounts.Refresh();
            foreach(var r in selected)if(accounts.Contains(r)&&!AccountList.SelectedItems.Contains(r))AccountList.SelectedItems.Add(r);
            foreach(var r in highlighted)if(monitor.Contains(r)&&!AccountGrid.SelectedItems.Contains(r))AccountGrid.SelectedItems.Add(r);
            issueKey=null;
        }
        internal void ResortLeaderFirst()
        {
            using(monitor.DeferRefresh())
            {
                monitor.SortDescriptions.Clear();
                monitor.SortDescriptions.Add(new SortDescription("LeaderRank",ListSortDirection.Ascending));
                monitor.SortDescriptions.Add(new SortDescription("Name",ListSortDirection.Ascending));
            }
        }
        void TickAll(bool value)
        {
            if(demo)return;
            foreach(var r in monitor.Cast<AccountRow>().Where(r=>r.CanTick).ToArray())r.Enabled=value;
            UpdateCards();
        }
        UIElement MonitorPage()
        {
            var cards=new UniformGrid{Columns=4};
            Action<string,TextBlock> metric=(key,number)=>{
                var content=Stack(Text(Lang.T(key),CopierTheme.TextSecondary),number);
                if(number==PausedValue)
                {
                    var b=Button(key,ToggleIssues);b.Content=content;b.Background=CopierTheme.Surface;
                    b.HorizontalContentAlignment=HorizontalAlignment.Left;b.Padding=new Thickness(11,6,11,6);cards.Children.Add(b);
                }
                else cards.Children.Add(Card(content,8));
            };
            metric("Active / Selected",ActiveValue);metric("Paused / Locked",PausedValue);
            metric("Unprotected Lots",LotsValue);metric("Follower P/L",PnlValue);
            monitor.Filter=FilterRow;ResortLeaderFirst();AccountGrid.ItemsSource=monitor;
            AccountGrid.SelectionChanged+=(s,e)=>Summary();
            Search.TextChanged+=(s,e)=>monitor.Refresh();filter.SelectionChanged+=(s,e)=>monitor.Refresh();
            group.Click+=(s,e)=>{
                monitor.GroupDescriptions.Clear();
                if(group.IsChecked==true)monitor.GroupDescriptions.Add(new PropertyGroupDescription("Firm"));
            };
            var groupHeader=CopierTheme.Node<TextBlock>();groupHeader.SetBinding(TextBlock.TextProperty,new Binding("Name"));
            groupHeader.SetValue(TextBlock.ForegroundProperty,Gold);groupHeader.SetValue(FrameworkElement.MarginProperty,new Thickness(8,6,8,6));
            AccountGrid.GroupStyle.Add(new GroupStyle{HeaderTemplate=new DataTemplate{VisualTree=groupHeader}});
            BuildColumns();
            var bar=Wrap(Text(Lang.T("Search")+"  ",Muted),Search,filter,Button("Tick All",()=>TickAll(true)),
                Button("Untick All",()=>TickAll(false)),group,ColumnsButton);
            var tools=Wrap(EditButton("Edit",()=>EditSelection(Highlighted(),false)),EditButton("Bulk Apply",()=>EditSelection(Highlighted(),true)),RefollowButton);
            var danger=Wrap(FlatSelected,FlatFollowers);danger.Margin=new Thickness(14,0,0,0);
            var bottom=Fill(tools,null,null,null,danger);
            return Fill(AccountGrid,Stack(cards,bar),bottom);
        }
        void EditSelection(AccountRow[] rows,bool bulk)
        {if(EditRows!=null)EditRows(rows,bulk);}
        void Summary()
        {
            Selection.Text=Lang.F("{0} highlighted · {1} ticked",AccountGrid.SelectedItems.Count,Rows.Count(r=>r.Enabled&&r.Role!="Leader"));
        }
        static FrameworkElementFactory LabelCell(string path,bool number=false,string brush=null,string tip=null)
        {
            var cell=CopierTheme.Node<TextBlock>();cell.SetBinding(TextBlock.TextProperty,new Binding(path));
            cell.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            cell.SetValue(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis);
            if(number){cell.SetValue(TextBlock.FontFamilyProperty,CopierTheme.Mono);cell.SetValue(TextBlock.FontSizeProperty,14d);}
            if(brush!=null)cell.SetBinding(TextBlock.ForegroundProperty,new Binding(brush));
            cell.SetBinding(FrameworkElement.ToolTipProperty,new Binding(tip??path));return cell;
        }
        static DataGridTemplateColumn Column(DataGrid grid,string title,double width,FrameworkElementFactory node)
        {
            var c=new DataGridTemplateColumn{Header=Lang.T(title),CellTemplate=new DataTemplate{VisualTree=node},
                Width=width==0?new DataGridLength(1,DataGridLengthUnitType.Star):new DataGridLength(width),MinWidth=width==0?118:width};
            grid.Columns.Add(c);return c;
        }
        FrameworkElementFactory Toggle(string path,string key,string enabled)
        {
            var c=CopierTheme.Node<CheckBox>();
            c.SetValue(FrameworkElement.HorizontalAlignmentProperty,HorizontalAlignment.Center);
            c.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            c.SetValue(Control.PaddingProperty,new Thickness(0));
            c.SetValue(FrameworkElement.ToolTipProperty,Lang.T(key));
            c.SetValue(System.Windows.Automation.AutomationProperties.NameProperty,Lang.T(key));
            c.SetBinding(ToggleButton.IsCheckedProperty,new Binding(path){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.PropertyChanged});
            c.SetBinding(UIElement.IsEnabledProperty,new Binding(enabled));return c;
        }
        readonly Dictionary<string,DataGridColumn> extra=new Dictionary<string,DataGridColumn>();
        void BuildColumns()
        {
            Column(AccountGrid,"On",48,Toggle("Enabled","Follow","CanTick"));
            Column(AccountGrid,"Account",0,LabelCell("DisplayName",false,null,"Name"));
            var stack=CopierTheme.Node<StackPanel>();stack.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
            var dot=CopierTheme.Node<TextBlock>(stack);dot.SetValue(TextBlock.TextProperty,"● ");
            dot.SetBinding(TextBlock.ForegroundProperty,new Binding("ConnLight"));dot.SetBinding(FrameworkElement.ToolTipProperty,new Binding("ConnectionShown"));
            dot.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            var badge=CopierTheme.Node<Border>(stack);badge.SetValue(Border.BackgroundProperty,CopierTheme.Hover);
            badge.SetValue(Border.CornerRadiusProperty,new CornerRadius(9));badge.SetValue(Border.PaddingProperty,new Thickness(6,2,6,2));
            badge.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
            badge.AppendChild(LabelCell("StateText",false,"StateInk","StateDetail"));
            Column(AccountGrid,"State",126,stack);
            Column(AccountGrid,"Qty",58,LabelCell("SignedQty",true));
            Column(AccountGrid,"Size",133,LabelCell("SizeText",true));
            Column(AccountGrid,"P/L",112,LabelCell("PnlText",true,"PnlInk"));
            Column(AccountGrid,"TP/SL",78,Toggle("CopyAtm","Mirror TP/SL","CanEdit"));
            var actions=CopierTheme.Node<StackPanel>();actions.SetValue(StackPanel.OrientationProperty,Orientation.Horizontal);
            Action<string,string,Action<AccountRow>> add=(key,enabled,action)=>{
                var b=CopierTheme.Node<Button>(actions);
                if(key=="Pause")b.SetBinding(ContentControl.ContentProperty,new Binding("PauseLabel"));
                else b.SetValue(ContentControl.ContentProperty,Lang.T(key));
                b.SetValue(FrameworkElement.MinHeightProperty,32d);b.SetValue(Control.PaddingProperty,new Thickness(6,1,6,1));
                b.SetValue(FrameworkElement.MarginProperty,new Thickness(0,2,4,2));
                if(key=="Flat")b.SetValue(Control.ForegroundProperty,Bad);
                b.SetBinding(UIElement.IsEnabledProperty,new Binding(enabled));
                b.AddHandler(ButtonBase.ClickEvent,new RoutedEventHandler((s,e)=>{if(!demo)action((AccountRow)((Button)s).DataContext);}));
            };
            add("Pause","CanPause",r=>{if(PauseRow!=null)PauseRow(r,!r.Paused);});
            add("Flat","CanFlat",r=>{if(FlatRow!=null)FlatRow(r);});
            add("Edit","CanEdit",r=>{if(RowSettings!=null)RowSettings(r);});
            Column(AccountGrid,"Actions",210,actions);
            Action<string,string,double> opt=(key,path,width)=>extra[key]=Column(AccountGrid,key,width,LabelCell(path));
            opt("Full Acct","Name",205);opt("Group","Group",134);opt("Ratio","RatioText",84);opt("Fixed Qty","FixedQty",108);
            opt("Max","MaxText",84);opt("Cap","CapText",98);opt("Tgt","TargetText",94);opt("DLL","LossText",120);
            extra["Flat@Lim"]=Column(AccountGrid,"Flat@Lim",118,Toggle("FlatOnLimit","Flat on Limit","CanEdit"));
            extra["Re-follow"]=Column(AccountGrid,"Re-follow",124,Toggle("AutoRefollow","Auto Re-follow","CanEdit"));
            extra["Drift"]=Column(AccountGrid,"Drift",112,LabelCell("ConsistencyBadgeShown",true,"ConsistencyInk","ConsistencyTip"));
            extra["Bal"]=Column(AccountGrid,"Bal",137,LabelCell("BalanceText",true,null,"BalanceDetail"));
            opt("Conn","ConnectionShown",146);opt("Preset","Preset",226);ApplyColumns(new HashSet<string>());
        }
        internal void ApplyColumns(HashSet<string> visible)
        {foreach(var p in extra)p.Value.Visibility=visible.Contains(p.Key)?Visibility.Visible:Visibility.Collapsed;}
        void SaveColumns()
        {
            if(ColumnsChanged!=null)ColumnsChanged(new HashSet<string>(extra.Where(p=>p.Value.Visibility==Visibility.Visible).Select(p=>p.Key)));
        }
        void OpenColumns()
        {
            var menu=Menu(ColumnsButton);
            foreach(var p in extra)Add(menu,(p.Value.Visibility==Visibility.Visible?"✓  ":"    ")+Lang.T(p.Key),()=>{
                p.Value.Visibility=p.Value.Visibility==Visibility.Visible?Visibility.Collapsed:Visibility.Visible;SaveColumns();
            });
            menu.IsOpen=true;
        }
        internal readonly ListBox Categories=new ListBox{Width=196,Margin=new Thickness(0,6,8,0)};
        readonly ContentControl categoryBody=new ContentControl{HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Top};
        readonly TextBlock details=Text(""),presetNotes=Text(""),presetChanges=Text("",Gold),presetScope=Text("",Muted);
        internal readonly SettingsForm DefaultsForm=new SettingsForm(new RiskSettings(),SettingsForm.CopyFields);
        internal readonly ComboBox FirmBox=Combo("Firm",PresetCatalog.All.Select(p=>p.Firm).Distinct(),250),
            PlanBox=Combo("Plan",new string[0],270),SizeBox=Combo("Size",new string[0]),Boundary=Combo("Boundary Action",new[]{Lang.T("Pause new entries"),Lang.T("Notify only")},230);
        internal readonly TextBox ZoneBox=Input("Windows Timezone ID","Central Standard Time",270),HourBox=Input("Reset Hour (0–23)","17",80),
            DriftBox=Input("Drift warning ticks","1",80),EmailBox=Input("To","",272),CooldownBox=Input("Cooldown seconds","600",110);
        internal readonly CheckBox OptionalLoss=Check("Apply optional soft DLL"),Sound=Check("Play sound alerts"),
            Email=Check("Enable Email Alerts"),CurrencyBox=Check("Show currency symbol",true);
        internal readonly TextBlock FolderNote=Text("",Muted),NotifyStatus=Text(""),SaveStatus=Text("",Gold);
        internal readonly StackPanel EmailPanel=new StackPanel();
        readonly Dictionary<string,CheckBox> events=new Dictionary<string,CheckBox>(),asks=new Dictionary<string,CheckBox>();
        internal CheckBox AskBox(string kind){return asks[kind];}
        static string PlanName(Preset preset){return preset.Plan=="Combine 標準"?Lang.T("Combine Standard"):preset.Plan;}
        internal Preset SelectedPreset
        {get{return PresetCatalog.All.FirstOrDefault(p=>p.Firm==(string)FirmBox.SelectedItem&&PlanName(p)==(string)PlanBox.SelectedItem&&p.Size==(string)SizeBox.SelectedItem);}}
        void PresetPreview()
        {
            var preset=SelectedPreset;if(preset==null)return;
            string loss=preset.RawLoss.Replace("無",Lang.T("Off")).Replace("可選",Lang.T("Optional")).Replace("Pause",Lang.T("Pause"));
            var selected=SelectedAccounts();
            presetScope.Text=Lang.F("Selected accounts ({0})",selected.Length)+"  "+string.Join(", ",selected.Select(r=>r.DisplayName));
            presetNotes.Text=Lang.F("Data {0} · Verify current firm rules. The evaluation target is not a daily target.",
                preset.Firm=="Take Profit Trader"?"2026-08-31":"2026-10-02")+"\n"+
                Lang.F("Target {0} · Drawdown {1} · DLL {2} · Mini cap {3}",preset.RawTarget,preset.RawDrawdown,loss,preset.RawContracts);
            presetChanges.Text=string.Join("\n",selected.Select(r=>{
                var next=preset.Apply(r.Settings,InstrumentBox.Text.Trim().Split(' ')[0].ToUpperInvariant(),OptionalLoss.IsChecked==true);
                return r.DisplayName+" · "+Lang.F("Max {0} → {1} · DLL {2} → {3} · Distance {4} · Consistency {5}% · Local trail off",
                    r.MaxContracts,next.MaxContracts,r.Loss,next.Loss,next.TrailDistance,next.Consistency);
            }));
        }
        void Details()
        {
            var rows=SelectedAccounts();
            if(rows.Length==0)details.Text=Lang.T("Select accounts first.");
            else if(rows.Length>1)details.Text=Lang.F("Selected accounts ({0})",rows.Length)+"\n"+string.Join(", ",rows.Select(r=>r.DisplayName));
            else
            {
                var r=rows[0];
                details.Text=r.Name+" · "+r.CurrencyCode+"\n\n"+Lang.T("Copy Settings")+"\n"+r.SizeText+" · "+r.CapText+
                    " · "+Lang.T("Mirror TP/SL")+" "+Lang.T(r.CopyAtm?"On":"Off")+"\n"+Lang.T("Auto Re-follow")+" "+Lang.T(r.AutoRefollow?"On":"Off")+
                    "\n\n"+Lang.T("Risk Limits")+"\n"+Lang.T("Daily Target")+" "+r.TargetText+" · "+Lang.T("Daily Loss")+" "+r.LossText+
                    "\n"+Lang.T("Equity Floor")+" "+r.Settings.Floor+" · "+r.ConsistencyAdvice+"\n\n"+Lang.T("Runtime State")+"\n"+r.RuntimeSummary;
            }
            PresetPreview();
        }
        UIElement SettingsPage()
        {
            accounts.Filter=o=>MatchRow((AccountRow)o,AccountSearch.Text);
            AccountSearch.TextChanged+=(s,e)=>accounts.Refresh();
            AccountList.ItemsSource=accounts;AccountList.SelectionChanged+=(s,e)=>Details();
            var left=Stack(Text(Lang.T("Search accounts"),Muted),AccountSearch,AccountList);left.Margin=new Thickness(0,0,14,0);
            var actions=Wrap(EditButton("Edit Account",()=>EditSelection(SelectedAccounts(),false)),
                EditButton("Bulk Apply...",()=>EditSelection(SelectedAccounts(),true)),Button("Apply Preset",()=>Categories.SelectedIndex=2),
                EditButton("Reset Baseline",()=>Send("resetOne")),Button("Reconcile / Unlock",()=>{
                    var rows=SelectedAccounts();
                    if(demo||rows.Length!=1){ToggleIssues();return;}
                    var item=Session.Reconciliation.FirstOrDefault(i=>i.AccountKey==rows[0].Name);
                    if(item!=null&&Reconcile!=null)Reconcile(item);
                    else if(rows[0].Latch.Locked&&UnlockRow!=null)UnlockRow(rows[0]);
                    else ToggleIssues();
                }));
            var accountPage=Fill(Stack(Heading("Selected Account"),details,actions),null,null,left);
            var defaultsPage=Stack(Heading("Copy Defaults"),DefaultsForm.Body,DefaultsForm.Preview,
                Text(Lang.T("Market exits still follow when Mirror TP/SL is off."),Muted),
                Wrap(EditButton("Save Defaults",()=>Send("defaults")),EditButton("Apply Defaults to Selected Followers",()=>Send("applyDefaults"))));
            Action setSizes=()=>{
                SizeBox.ItemsSource=PresetCatalog.All.Where(p=>p.Firm==(string)FirmBox.SelectedItem&&PlanName(p)==(string)PlanBox.SelectedItem).Select(p=>p.Size);
                SizeBox.SelectedIndex=0;PresetPreview();
            };
            Action setPlans=()=>{
                PlanBox.ItemsSource=PresetCatalog.All.Where(p=>p.Firm==(string)FirmBox.SelectedItem).Select(PlanName).Distinct();
                PlanBox.SelectedIndex=0;setSizes();
            };
            FirmBox.SelectionChanged+=(s,e)=>setPlans();PlanBox.SelectionChanged+=(s,e)=>setSizes();
            SizeBox.SelectionChanged+=(s,e)=>PresetPreview();OptionalLoss.Click+=(s,e)=>PresetPreview();
            InstrumentBox.TextChanged+=(s,e)=>PresetPreview();setPlans();
            var presets=Stack(Heading("Risk & Presets"),presetScope,Field("Firm",FirmBox),Field("Plan",PlanBox),Field("Size",SizeBox),
                presetNotes,OptionalLoss,presetChanges,Wrap(EditButton("Apply to Selected Accounts",()=>Send("preset")),ActionButton("Save All Settings","save")));
            var day=Stack(Heading("Session & Trading Day"),DayDry);
            var labels=new[]{"Confirm before Start","Confirm before Resume","Confirm before Flat (row)","Confirm before Flatten Scope"};
            for(int i=0;i<ConfirmPrefs.Kinds.Length;i++)
            {
                string k=ConfirmPrefs.Kinds[i];var cb=Check(labels[i],true);asks[k]=cb;day.Children.Add(cb);
                cb.Click+=(s,e)=>{if(!demo&&AskChanged!=null)AskChanged(k,cb.IsChecked==true);};
            }
            day.Children.Add(Heading("Trading-day boundary"));day.Children.Add(Field("Windows Timezone ID",ZoneBox));
            day.Children.Add(Field("Reset Hour (0–23)",HourBox));day.Children.Add(Field("Boundary Action",Boundary));
            day.Children.Add(Wrap(EditButton("Save Day Settings",()=>Send("day")),EditButton("Reset Baselines (when flat)",()=>Send("resetAll"))));
            EmailPanel.Children.Add(Field("To",EmailBox));
            var kinds=Wrap();
            foreach(string k in NotifyPrefs.Kinds){var cb=Check(NotifyPrefs.Label(k));events[k]=cb;kinds.Children.Add(cb);}
            EmailPanel.Children.Add(kinds);EmailPanel.Children.Add(Field("Cooldown seconds",CooldownBox));
            EmailPanel.Children.Add(Text(Lang.T("Set up the default email service in NinjaTrader → Tools → Options → General → Share services."),Muted));
            EmailPanel.Children.Add(Wrap(Button("Send Test",()=>{if(!demo&&NotifyTest!=null)NotifyTest(ReadNotify());})));
            Email.Checked+=(s,e)=>EmailPanel.Visibility=Visibility.Visible;
            Email.Unchecked+=(s,e)=>EmailPanel.Visibility=Visibility.Collapsed;
            var alerts=Stack(Heading("Alerts & Display"),Sound,Email,EmailPanel,NotifyStatus,Heading("Display"),
                Field("Drift warning ticks",DriftBox),CurrencyBox,Wrap(ActionButton("Save","alerts",true),
                Button("Reset Columns to Default",()=>{ApplyColumns(new HashSet<string>());SaveColumns();})),Heading("Settings folder"),FolderNote);
            var pages=new UIElement[]{accountPage,defaultsPage,presets,day,alerts}.Select(page=>Card(page,16)).ToArray();
            foreach(string name in new[]{"Accounts","Copy Defaults","Risk & Presets","Session & Trading Day","Alerts & Display"})
            {
                var label=Text(Lang.T(name));label.MaxWidth=169;Categories.Items.Add(Identify(label,name));
            }
            var pane=Scroll(categoryBody);
            Categories.SelectionChanged+=(s,e)=>{
                if(Categories.SelectedIndex<0)return;
                categoryBody.Content=pages[Categories.SelectedIndex];pane.ScrollToTop();Details();
            };
            Categories.SelectedIndex=0;
            return Fill(Fill(pane,null,SaveStatus),null,null,Categories);
        }
        internal void ShowNotify(NotifyPrefs.Settings prefs)
        {
            Email.IsChecked=prefs.EmailEnabled;Sound.IsChecked=prefs.SoundEnabled;EmailBox.Text=prefs.To;
            EmailPanel.Visibility=prefs.EmailEnabled?Visibility.Visible:Visibility.Collapsed;
            CooldownBox.Text=prefs.CooldownSeconds.ToString(CultureInfo.InvariantCulture);
            foreach(var pair in events)pair.Value.IsChecked=prefs.On.Contains(pair.Key);
        }
        internal NotifyPrefs.Settings ReadNotify()
        {
            int seconds;
            if(!int.TryParse(CooldownBox.Text,NumberStyles.None,CultureInfo.InvariantCulture,out seconds)||seconds>86400)return null;
            var value=new NotifyPrefs.Settings{To=EmailBox.Text.Trim(),SoundEnabled=Sound.IsChecked==true,EmailEnabled=Email.IsChecked==true,CooldownSeconds=seconds};
            foreach(var p in events)if(p.Value.IsChecked==true)value.On.Add(p.Key);
            return value;
        }
        internal bool ValidDay()
        {
            int h;if(!int.TryParse(HourBox.Text.Trim(),NumberStyles.Integer,CultureInfo.InvariantCulture,out h)||h<0||h>23)return false;
            try{TimeZoneInfo.FindSystemTimeZoneById(ZoneBox.Text.Trim());return true;}catch{return false;}
        }
        internal bool TryCommitSettings()
        {
            RiskSettings defaults;int ticks;var prefs=ReadNotify();
            return Rows.All(r=>!r.HasDraftError&&r.Settings.Valid())&&DefaultsForm.TryRead(out defaults)&&ValidDay()&&
                DisplayPrefs.TryParseTicks(DriftBox.Text,out ticks)&&prefs!=null&&(!prefs.EmailEnabled||prefs.Enabled);
        }
        internal void SetAvgWarnTicks(int value){DriftBox.Text=value.ToString(CultureInfo.InvariantCulture);}

        internal readonly TextBox LogBox=Input("Plain text","",double.NaN),LogSearch=Input("Search log","",141);
        internal readonly ComboBox LevelBox=Combo("Level",new[]{"All"}.Concat(LogClassifier.Levels).Select(x=>Lang.T(x)),100),
            LogAccount=Combo("Account",new[]{Lang.T("All")},136);
        internal readonly CheckBox Plain=Check("Plain text"),AutoScroll=Check("Auto-scroll",true);
        readonly ObservableCollection<LogLine> history=new ObservableCollection<LogLine>();
        ListCollectionView logView;
        internal IEnumerable<LogLine> FilteredLog {get{return logView.Cast<LogLine>();}}
        internal static string PrintLine(LogLine l)
        {return l.Time.ToString("HH:mm:ss",CultureInfo.InvariantCulture)+"  "+l.LevelText+"  "+l.MessageText;}
        UIElement LogsPage()
        {
            LogBox.IsReadOnly=true;LogBox.TextWrapping=TextWrapping.Wrap;LogBox.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
            LogBox.FontFamily=CopierTheme.Mono;LogBox.VerticalContentAlignment=VerticalAlignment.Top;LogBox.Visibility=Visibility.Collapsed;
            LogGrid.ItemsSource=logView=new ListCollectionView(history);
            logView.Filter=o=>{
                var l=(LogLine)o;
                return (LevelBox.SelectedIndex<=0||l.Level==LogClassifier.Levels[LevelBox.SelectedIndex-1])&&
                    (LogAccount.SelectedIndex<=0||l.Account==(string)LogAccount.SelectedItem)&&Matches(l.Text+" "+l.MessageText+" "+l.Account,LogSearch.Text);
            };
            var time=LabelCell("Time",true);time.SetBinding(TextBlock.TextProperty,new Binding("Time"){StringFormat="HH:mm:ss"});
            Column(LogGrid,"Time",92,time);Column(LogGrid,"Level",100,LabelCell("LevelText"));Column(LogGrid,"Account",155,LabelCell("Account"));
            Column(LogGrid,"Category",122,LabelCell("CategoryText"));Column(LogGrid,"Message",0,LabelCell("MessageText"));
            var style=new Style(typeof(DataGridRow),(Style)Resources[typeof(DataGridRow)]);
            foreach(var level in LogClassifier.Levels)
            {
                var trigger=new DataTrigger{Binding=new Binding("Level"),Value=level};
                trigger.Setters.Add(new Setter(Control.ForegroundProperty,level=="Error"||level=="Lock"?Bad:level=="Warn"?Warn:level=="Order"?Good:Ink));
                style.Triggers.Add(trigger);
            }
            LogGrid.RowStyle=style;
            LevelBox.SelectionChanged+=(s,e)=>RefreshLog();LogAccount.SelectionChanged+=(s,e)=>RefreshLog();LogSearch.TextChanged+=(s,e)=>RefreshLog();
            Plain.Click+=(s,e)=>RefreshLog();AutoScroll.Click+=(s,e)=>RefreshLog();
            var toolbar=Wrap(LevelBox,LogAccount,Text(Lang.T("Search")+"  ",Muted),LogSearch,AutoScroll,Plain,
                Button("Copy Selected",()=>{
                    var text=Plain.IsChecked==true?LogBox.SelectedText:string.Join(Environment.NewLine,LogGrid.SelectedItems.Cast<LogLine>().Select(PrintLine));
                    if(text.Length>0)try{Clipboard.SetText(text);}catch(System.Runtime.InteropServices.ExternalException){LogBox.SelectAll();}
                }),Button("Export (Masked)",()=>{if(!demo&&ExportLog!=null)ExportLog();}),
                Button("Clear Log",()=>{history.Clear();if(ClearQueue!=null)ClearQueue();RefreshLog();}));
            var body=new Grid();body.Children.Add(LogGrid);body.Children.Add(LogBox);
            return Fill(body,toolbar);
        }
        internal void RefreshLog()
        {
            logView.Refresh();bool plain=Plain.IsChecked==true;
            LogGrid.Visibility=plain?Visibility.Collapsed:Visibility.Visible;LogBox.Visibility=plain?Visibility.Visible:Visibility.Collapsed;
            if(plain)LogBox.Text=string.Join(Environment.NewLine,FilteredLog.Select(PrintLine));
            if(AutoScroll.IsChecked==true&&logView.Count>0)
            {
                if(plain)LogBox.ScrollToEnd();else LogGrid.ScrollIntoView(logView.GetItemAt(logView.Count-1));
            }
        }
        internal void AddLog(LogLine line)
        {
            history.Add(line);if(history.Count>2000)history.RemoveAt(0);
            if(!string.IsNullOrEmpty(line.Account)&&!LogAccount.Items.Contains(line.Account))
            {
                var keep=LogAccount.SelectedItem;
                LogAccount.ItemsSource=LogAccount.Items.Cast<string>().Concat(new[]{line.Account}).ToArray();LogAccount.SelectedItem=keep;
            }
            if(Plain.IsChecked==true)RefreshLog();
            else if(AutoScroll.IsChecked==true&&logView.Contains(line))LogGrid.ScrollIntoView(line);
        }
        internal void RebuildLog(IEnumerable<LogLine> lines)
        {history.Clear();foreach(var line in lines)AddLog(line);RefreshLog();}
        internal bool IssuesOpen {get{return drawer.Visibility==Visibility.Visible;}}
        internal void ToggleIssues()
        {drawer.Visibility=IssuesOpen?Visibility.Collapsed:Visibility.Visible;UpdateCards();}
        string issueKey;
        void UpdateIssues()
        {
            var cards=new List<Tuple<AccountRow,ReconciliationItem,string>>();
            foreach(var item in Session.Reconciliation)
                cards.Add(Tuple.Create(Rows.FirstOrDefault(r=>r.Name==item.AccountKey),item,
                    Lang.T(item.State.ToString())+" · "+Lang.Show(item.Reason)+"\n"+Lang.T("Provider Position")+" "+item.Position+
                    " · "+Lang.T("Working Orders")+" "+item.WorkingOrders+" · "+Lang.T("Pending Callbacks")+" "+item.PendingCallbacks));
            foreach(var r in Rows.Concat(OfflineLocks))
            {
                var f=Session.Followers.FirstOrDefault(t=>t.Name==r.Name);
                var messages=new List<string>();
                if(r.Latch.Locked)messages.Add(Lang.T("Locked")+" · "+r.ConnectionShown+" · "+Lang.Show(r.Latch.Reason));
                else if(f!=null&&!string.IsNullOrEmpty(f.Reason))messages.Add(Lang.Show(f.Reason));
                if(f!=null&&f.Unprotected>0)messages.Add(Lang.T("Unprotected Lots")+" "+f.Unprotected);
                if(r.Paused||r.SessionPaused&&r.Enabled)messages.Add(Lang.T("Paused"));
                if(r.Advice.Length>0)messages.Add(r.Advice);
                if(messages.Count>0)cards.Add(Tuple.Create(r,(ReconciliationItem)null,string.Join("\n",messages)+"\n"+Lang.T("Qty")+" "+r.SignedQty));
            }
            IssuesButton.Content=Lang.F("Issues ({0})",cards.Count);
            IssuesButton.Foreground=cards.Count==0?Muted:Session.State==SessionState.Error||Session.Locked>0?Bad:Warn;
            if(!IssuesOpen)return;
            var key=string.Join("|",cards.Select(x=>(x.Item2==null?x.Item1.Name:x.Item2.RequestId)+x.Item3))+InstrumentBox.Text+Session.Attached;
            if(key==issueKey)return;issueKey=key;issueList.Children.Clear();
            if(cards.Count==0)issueList.Children.Add(Text(Lang.T("No issues"),Good));
            foreach(var card in cards)
            {
                var row=card.Item1;var item=card.Item2;var name=item==null?row.Name:item.AccountKey;
                var tools=Wrap();
                if(item!=null)tools.Children.Add(Button("Reconcile",()=>{if(!demo&&Reconcile!=null)Reconcile(item);},true));
                if(row!=null&&row.Latch.Locked&&row.Connection!="Disconnected"&&item==null&&!row.FlattenPending)tools.Children.Add(Button("Unlock",()=>{if(!demo&&UnlockRow!=null)UnlockRow(row);}));
                tools.Children.Add(Button("View Logs",()=>{
                    Sections.SelectedIndex=2;LevelBox.SelectedIndex=0;LogAccount.SelectedIndex=0;LogSearch.Text=name;ToggleIssues();
                }));
                if(row!=null&&row.Connection!="Disconnected")tools.Children.Add(Button("Edit",()=>{if(!demo&&RowSettings!=null)RowSettings(row);}));
                issueList.Children.Add(Card(Stack(Text(name+" · "+(item==null?InstrumentBox.Text:item.InstrumentKey),Gold),Text(card.Item3),tools)));
            }
        }
        internal void UpdateCards()
        {
            var session=Session;bool attached=session.Attached;
            StatusText.Text=Lang.T(session.State.ToString());
            StatusText.Foreground=session.State==SessionState.Copying?Good:session.State==SessionState.Error?Bad:session.State==SessionState.Paused?Warn:Off;
            ((Border)DryPill.Parent).Visibility=(attached?session.DryRun:DryRunBox.IsChecked==true)?Visibility.Visible:Visibility.Collapsed;
            ActiveValue.Text=session.Active+" / "+session.Followers.Length;PausedValue.Text=session.Paused+" / "+session.Locked;
            int lots=session.Followers.Sum(t=>t.Unprotected);
            LotsValue.Text=lots.ToString();LotsValue.Foreground=lots>0?Bad:Ink;
            string currency=MonitorSummary.SingleCurrency(session.Followers.Select(t=>t.Currency));
            PnlValue.Text=currency==null&&session.Followers.Length>0?Lang.T("Mixed CCY"):MonitorSummary.Money(session.FollowerPnl,ShowCurrency?currency:"");
            PnlValue.Foreground=session.FollowerPnl<0?Bad:session.FollowerPnl>0?Good:Ink;
            Footer.Text=Lang.T("Follower P/L")+"   "+PnlValue.Text;
            bool editable=!attached&&!StartPending;
            StartButton.IsEnabled=!demo&&editable&&session.Reconciliation.Length==0;
            LanguageBox.IsEnabled=LeaderBox.IsEnabled=InstrumentBox.IsEnabled=Picker.IsEnabled=UseFront.IsEnabled=RefreshButton.IsEnabled=editable;
            DryRunBox.IsEnabled=DayDry.IsEnabled=!demo&&editable;
            PauseButton.Content=Lang.T(session.CanResume?"▶ Resume":"⏸ Pause Entries");
            StopButton.IsEnabled=FlatFollowers.IsEnabled=!demo&&attached;
            PauseButton.IsEnabled=!demo&&attached&&(session.CanResume||session.State==SessionState.Copying);
            FlatSelected.IsEnabled=!demo&&!StartPending;
            if(StartPending&&!demo)StopButton.IsEnabled=true;
            foreach(var b in editButtons)b.IsEnabled=!demo&&editable;
            foreach(var r in Rows)
            {
                r.Editable=!demo&&editable;r.Managed=attached&&session.Followers.Any(t=>t.Name==r.Name);
                r.SessionAttached=attached;r.SessionPaused=session.State==SessionState.Paused;r.SessionFault=session.State==SessionState.Error;r.Demo=demo||StartPending;
                r.ShowCurrency=ShowCurrency;r.Changed();
            }
            int count=attached?Rows.Count(r=>r.Managed&&Refollow.Eligible(r.ExitClosed,r.Enabled||r.FollowPending,r.Latch.Locked,r.Paused,r.Connection=="Connected",r.Position)):0;
            RefollowButton.Content=Lang.F("Re-follow Closed ({0})",count);RefollowButton.IsEnabled=!demo&&count>0;
            if(filter.SelectedIndex>0&&Rows.Any(r=>monitor.Contains(r)!=FilterRow(r)))monitor.Refresh();
            Summary();UpdateIssues();Details();
        }
    }
    public class KINFXTradeCopier : AddOnBase
    {
        readonly Dictionary<Window,Tuple<NTMenuItem,NTMenuItem>> menus=new Dictionary<Window,Tuple<NTMenuItem,NTMenuItem>>();
        protected override void OnStateChange() {if(State==State.SetDefaults){Name="KINFXTradeCopier";Description="KINFX multi-account copier with local risk Dashboard";}else if(State==State.Active)Live=this;else if(State==State.Terminated&&ReferenceEquals(Live,this))Live=null;}
        // The active AddOn instance: email alerts go through its NinjaScript.SendMail (NinjaTrader's default email share service).
        internal static volatile KINFXTradeCopier Live;
        internal void Mail(string to,string subject,string body){SendMail(to,subject,body);}
        protected override void OnWindowCreated(Window window)
        {
            if(!(window is ControlCenter))return;var parent=window.FindFirst("ControlCenterMenuItemNew") as NTMenuItem;if(parent==null)return;
            var item=new NTMenuItem {Header="KINFX Trade Copier",Style=Application.Current.TryFindResource("MainMenuItem") as Style};item.Click+=Open;parent.Items.Add(item);menus[window]=Tuple.Create(parent,item);
        }
        void Open(object s,RoutedEventArgs e) {Core.Globals.RandomDispatcher.BeginInvoke(new Action(()=>new KINFXTradeCopierWindow().Show()));}
        protected override void OnWindowDestroyed(Window window) {Tuple<NTMenuItem,NTMenuItem> pair;if(menus.TryGetValue(window,out pair)){pair.Item2.Click-=Open;pair.Item1.Items.Remove(pair.Item2);menus.Remove(window);}}
    }
    public class KINFXTradeCopierWindow : NTWindow,IWorkspacePersistence
    {
        public KINFXTradeCopierWindow()
        {
            Caption="KINFX Trade Copier";Width=1160;Height=840;MinWidth=960;MinHeight=560;
            var tabs=new TabControl();CopierTheme.Apply(tabs);Background=CopierTheme.Canvas;TabControlManager.SetIsMovable(tabs,false);TabControlManager.SetCanAddTabs(tabs,false);TabControlManager.SetCanRemoveTabs(tabs,false);TabControlManager.SetFactory(tabs,new KINFXTradeCopierWindowFactory());Content=tabs;tabs.AddNTTabPage(new KINFXTradeCopierTab());
            Loaded+=(s,e)=>{if(WorkspaceOptions==null)WorkspaceOptions=new WorkspaceOptions("KINFX-"+Guid.NewGuid().ToString("N"),this);};
            Closing+=(s,e)=>{foreach(var tab in tabs.Items.OfType<KINFXTradeCopierTab>())if(!tab.CanClose()){e.Cancel=true;new ConfirmationDialog(Lang.T("Close blocked: copier still manages positions / working orders. Guarded pause keeps exits managed. Flatten or resolve the selected instrument, then Stop when flat."),null,false,true){Owner=this}.ShowDialog();break;}};
        }
        public WorkspaceOptions WorkspaceOptions {get;set;}
        public void Restore(XDocument document,XElement element) {if(MainTabControl!=null)MainTabControl.RestoreFromXElement(element);}
        public void Save(XDocument document,XElement element) {if(MainTabControl!=null)MainTabControl.SaveToXElement(element);}
    }
    static class PlatformPositionContract
    {
        static bool probed,ready;
        static System.Reflection.PropertyInfo averagePrice,tickSize;
        public static bool Ready { get { return Probe(); } }
        public static bool Probe()
        {
            if(probed)return ready;
            probed=true;ready=false;
            try
            {
                var avg=typeof(Position).GetProperty("AveragePrice",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public);
                var tick=typeof(MasterInstrument).GetProperty("TickSize",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.Public);
                ready=PositionConsistency.ContractsReady(IsDoubleReader(avg),IsDoubleReader(tick));
                if(ready){averagePrice=avg;tickSize=tick;}
            }
            catch{ready=false;}
            return ready;
        }
        static bool IsDoubleReader(System.Reflection.PropertyInfo property)
        {
            return property!=null&&property.CanRead&&property.PropertyType==typeof(double)&&property.GetIndexParameters().Length==0;
        }
        public static bool TryTickSize(Instrument instrument,out double tick)
        {
            tick=0;
            if(!Probe()||instrument==null||instrument.MasterInstrument==null||tickSize==null)return false;
            object value;
            try{value=tickSize.GetValue(instrument.MasterInstrument,null);}catch{return false;}
            if(!(value is double))return false;
            double n=(double)value;
            if(!RiskPolicy.Finite(n)||n<=0)return false;
            tick=n;return true;
        }
        public static bool TryRead(Account account,Instrument instrument,out int signedQty,out double average,out bool hasAverage)
        {
            signedQty=0;average=0;hasAverage=false;
            if(!Probe()||averagePrice==null||account==null||instrument==null)return false;
            Position position;object value;
            lock(account.Positions)
            {
                position=account.Positions.FirstOrDefault(x=>x.Instrument!=null&&x.Instrument.FullName==instrument.FullName);
                if(position==null)return true;
                signedQty=position.Quantity*(position.MarketPosition==MarketPosition.Long?1:position.MarketPosition==MarketPosition.Short?-1:0);
                if(signedQty==0)return true;
                // Same lock as the quantity, so a fill between the two reads cannot pair a new average with an old quantity.
                try{value=averagePrice.GetValue(position,null);}catch{return true;}
            }
            if(value is double)
            {
                double n=(double)value;
                if(RiskPolicy.Finite(n)&&n>0){average=n;hasAverage=true;}
            }
            return true;
        }
    }
    public class KINFXTradeCopierTab : NTTabPage
    {
        DashboardView dashboard; // replaced when the language changes (see ChangeLanguage)
        readonly CopierEngine engine;
        readonly DispatcherTimer timer;
        readonly Queue<LogLine> logs=new Queue<LogLine>();
        const int LogCap=2000;
        bool logFileErrorLogged=false;
        internal void RedrawLog(){dashboard.RebuildLog(logs);}
        // Daily log lines are buffered and written once per timer tick (and on close), not one open/write/close per line on the UI thread.
        // Each line goes to the file of its own date, so a line logged at 23:59:59 and flushed after midnight stays in that day's file.
        readonly List<LogLine> dailyPending=new List<LogLine>();
        void AppendDailyFile(LogLine line)
        {
            if(logFileErrorLogged||line==null)return;
            dailyPending.Add(line);
            if(dailyPending.Count>=500)FlushDailyFile();
        }
        readonly object closeFileLock=new object();
        void CloseTimeFileLine(string message)
        {
            if(logFileErrorLogged)return;
            try
            {
                var line=LogClassifier.Classify(message??"",new string[0]);line.Time=DateTime.Now;
                string dir=Path.Combine(DirectoryPath,"logs");
                lock(closeFileLock){Directory.CreateDirectory(dir);foreach(var file in LogClassifier.DailyFiles(new[]{line}))File.AppendAllText(Path.Combine(dir,file.Key),file.Value,new System.Text.UTF8Encoding(false));}
            }
            catch{}
        }
        void FlushDailyFile()
        {
            lock(closeFileLock)FlushDailyFileLocked();
        }
        void FlushDailyFileLocked()
        {
            if(dailyPending.Count==0)return;
            var batch=dailyPending.ToArray();dailyPending.Clear();
            if(logFileErrorLogged)return;
            try
            {
                string dir=Path.Combine(DirectoryPath,"logs");Directory.CreateDirectory(dir);
                foreach(var file in LogClassifier.DailyFiles(batch))
                    File.AppendAllText(Path.Combine(dir,file.Key),file.Value,new System.Text.UTF8Encoding(false));
            }
            catch(Exception ex)
            {
                logFileErrorLogged=true;
                var err=LogClassifier.Classify("Log file write failed (daily log disabled for this session): "+LogExport.Reason(ex),dashboard.Rows.Select(r=>r.Name));err.Time=DateTime.Now;
                logs.Enqueue(err);while(logs.Count>LogCap)logs.Dequeue();dashboard.AddLog(err);
            }
        }
        void ExportLogFile()
        {
            try
            {
                string dir=Path.Combine(DirectoryPath,"logs");Directory.CreateDirectory(dir);
                string file=Path.Combine(dir,"export-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".txt");
                var names=dashboard.Rows.Select(r=>r.Name).Concat(saved.Keys).Concat(logs.Select(l=>l.Account)).Where(n=>!string.IsNullOrEmpty(n)).Distinct().ToArray();
                var sb=new System.Text.StringBuilder();
                foreach(var l in dashboard.FilteredLog)sb.Append(l.Time.ToString("yyyy-MM-dd HH:mm:ss")).Append("  ").Append(l.Level).Append("  ").Append(LogExport.Mask(l.Text,names)).AppendLine();
                File.WriteAllText(file,sb.ToString(),new System.Text.UTF8Encoding(false));
                Log("Log exported to "+Path.GetFileName(file)+" (account names masked).");
            }
            catch(Exception ex){Log("Log export failed: "+LogExport.Reason(ex));}
        }
        // ---- Email alerts: notify.txt + NinjaTrader's default email share service (no password or SMTP server in KINFX). ----
        string NotifyPath {get{return Path.Combine(DirectoryPath,"notify.txt");}}
        NotifyPrefs.Settings notify=NotifyPrefs.Defaults();readonly NotifyPrefs.Limiter notifyLimiter=new NotifyPrefs.Limiter();
        static NotifyPrefs.Settings LoadNotify(string path){try{if(File.Exists(path))return NotifyPrefs.Parse(File.ReadAllLines(path));}catch{}return NotifyPrefs.Defaults();}
        bool SaveNotify(NotifyPrefs.Settings s)
        {
            if(s==null||s.EmailEnabled&&!s.Enabled){SetNotifyStatus(Lang.T("Not saved: enter one plain email address like name@example.com"),true);return false;}
            if(!NotifyPrefs.IsAddress(s.To))s.To="";
            try
            {
                Directory.CreateDirectory(DirectoryPath);SettingsStore.AtomicWriteLines(NotifyPath,NotifyPrefs.Serialize(s));
                notify=s;SetNotifyStatus(Lang.T(s.Enabled?"Saved. Alerts are on.":"Saved. Alerts are off."),false);return true;
            }
            catch(Exception ex){Report("Settings NOT saved: "+LogExport.Reason(ex),true);return false;}
        }
        void SetNotifyStatus(string text,bool bad){if(dashboard!=null&&dashboard.NotifyStatus!=null){dashboard.NotifyStatus.Text=text;dashboard.NotifyStatus.Foreground=bad?DashboardView.Bad:DashboardView.Muted;}}
        void TestNotify(NotifyPrefs.Settings s)
        {
            if(s==null||!NotifyPrefs.IsAddress(s.To)){SetNotifyStatus(Lang.T("Enter one plain email address like name@example.com first."),true);return;}
            SendNotifyMail(s.To,"KINFX Trade Copier: test","Test mail from KINFX Trade Copier through NinjaTrader's email share service. No order was sent.",true);
        }
        // Called for every recorded log line on the UI thread. Mail is handed to NinjaTrader off the UI thread; a failure is logged once
        // (as Warn, so it never mails itself) and never affects copying.
        void NotifyFor(LogLine line)
        {
            string kind=NotifyPrefs.KindOf(line);
            if(notify.SoundEnabled&&(kind==NotifyPrefs.Lock||kind==NotifyPrefs.Error||kind==NotifyPrefs.Limit||kind==NotifyPrefs.Disconnect||line.Level=="Error"||line.Level=="Lock"))
            {
                try{System.Media.SystemSounds.Exclamation.Play();}catch{ /* Optional audio cannot interrupt the session. */ }
            }
            var mail=NotifyPrefs.Decide(notify,notifyLimiter,line,dashboard.Rows.Select(r=>r.Name),DateTime.Now);
            if(mail!=null)SendNotifyMail(notify.To,mail.Subject,mail.Body,false);
        }
        DateTime notifyFailLoggedAt=DateTime.MinValue;
        void SendNotifyMail(string to,string subject,string body,bool test)
        {
            System.Threading.Tasks.Task.Run(()=>
            {
                string err=null;
                try{var live=KINFXTradeCopier.Live;if(live==null)throw new InvalidOperationException("KINFX AddOn is not active in NinjaTrader");live.Mail(to,subject,body);}
                catch(Exception ex){err=ex.GetBaseException().Message;}
                Dispatch(()=>
                {
                    if(err==null){if(test){Log("Email test handed to NinjaTrader for "+LogExport.Mask(to,new string[0])+"; check the inbox and NinjaTrader's log.");SetNotifyStatus(Lang.T("Test handed to NinjaTrader. Check your inbox; if nothing arrives, check Tools > Options > General > Share services."),false);}}
                    else{if(test||DateTime.Now-notifyFailLoggedAt>=TimeSpan.FromMinutes(10)){if(!test)notifyFailLoggedAt=DateTime.Now;Log("Email alert not sent (blocked by NinjaTrader share service): "+err);}if(test)SetNotifyStatus(Lang.T("Email not sent: ")+err,true);}
                });
            });
        }
        readonly Dictionary<string,SavedAccount> saved=new Dictionary<string,SavedAccount>();
        string instanceId=Guid.NewGuid().ToString("N"),zone="Central Standard Time",lastDay="";
        int resetHour=17,persistTicks,avgWarnTicks=DisplayPrefs.DefaultAvgWarnTicks;
        bool cleaned,loading,settingsCorrupt;
        // Set while Cleanup runs: Log() then records synchronously (the dispatcher queue is not drained after close), so close-time lines reach the daily file.
        bool closing;
        string leaderName="";
        readonly HashSet<string> estimatedLogged=new HashSet<string>(StringComparer.Ordinal);
        public KINFXTradeCopierTab()
        {
            TabName="Dashboard";Lang.Set(LoadLanguage(LanguagePath));askSkipped=LoadAsk(AskPath);dashboard=new DashboardView();Content=dashboard;
            engine=new CopierEngine(Log,OnTelemetry,(attached,status)=>Dispatch(QueueSnapshot),PersistLatch);
            engine.EventSink=e=>RecordLog(e.Message,e);
            avgWarnTicks=LoadAvgWarnTicks();dashboard.SetAvgWarnTicks(avgWarnTicks);
            WireDashboard();
            LoadDefault();ShowSettings();Refresh();syncNames=CurrentAccountNames();
            timer=new DispatcherTimer(TimeSpan.FromSeconds(1),DispatcherPriority.Background,(s,e)=>{Tick();FlushDailyFile();},Dispatcher);timer.Start();
        }
        bool modal;
        bool Show(CopierDialog dialog)
        {
            if(modal)return false;
            modal=true;
            try{dialog.Owner=Window.GetWindow(this);return dialog.ShowDialog()==true;}
            finally{modal=false;}
        }
        void WireDashboard()
        {
            dashboard.LanguageChanging=ChangeLanguage;dashboard.Command=Command;
            dashboard.PauseRow=Pause;dashboard.RowSettings=r=>Safe(()=>Edit(new[]{r},false));
            dashboard.FollowRow=Follow;dashboard.FlatRow=r=>Safe(()=>FlatOne(r));
            dashboard.UnlockRow=r=>Safe(()=>RequestUnlock(r));dashboard.Reconcile=item=>Safe(()=>Review(item));
            dashboard.EditRows=(rows,batch)=>Safe(()=>Edit(rows,batch));
            ShowAsk();dashboard.AskChanged=SetAsk;
            notify=LoadNotify(NotifyPath);dashboard.ShowNotify(notify);dashboard.NotifyTest=TestNotify;
            dashboard.ApplyColumns(LoadColumns(ColumnsPath));dashboard.ColumnsChanged=SaveColumns;
            dashboard.LeaderBox.SelectionChanged+=(s,e)=>{
                if(engine.Attached||loading)return;
                leaderName=dashboard.LeaderBox.SelectedItem as string??"";
                foreach(var row in dashboard.Rows)
                {
                    row.Role=row.Name==leaderName?"Leader":"Follower";
                    if(row.Role=="Leader")row.Enabled=false;
                    row.Changed();
                }
                dashboard.ResortLeaderFirst();dashboard.UpdateCards();
            };
            dashboard.InstrumentBox.LostKeyboardFocus+=(s,e)=>Safe(NormalizeInstrumentBox);
            dashboard.InstrumentBox.KeyDown+=(s,e)=>{if(e.Key==System.Windows.Input.Key.Enter){Safe(NormalizeInstrumentBox);e.Handled=true;}};
            dashboard.InstrumentPicked=()=>Safe(()=>{if(!engine.Attached){RecordRecent(dashboard.InstrumentBox.Text);NormalizeInstrumentBox();}});
            dashboard.RecentRoots=LoadRecent;dashboard.ExportLog=ExportLogFile;dashboard.ClearQueue=()=>logs.Clear();
            ShowSettings();
        }
        void ShowSettings()
        {
            dashboard.ZoneBox.Text=zone;dashboard.HourBox.Text=resetHour.ToString(CultureInfo.InvariantCulture);
            dashboard.Boundary.SelectedIndex=boundaryMode==BoundaryMode.Notify?1:0;
            dashboard.DefaultsForm.Load(Defaults.NewAccount());
            dashboard.ShowCurrency=Display.ShowCurrency;dashboard.CurrencyBox.IsChecked=Display.ShowCurrency;
            dashboard.SetAvgWarnTicks(avgWarnTicks);dashboard.FolderNote.Text=DirectoryPath;
        }
        void Safe(Action work)
        {
            try{work();}
            catch(Exception ex){Report("UI action failed: "+LogExport.Detail(ex),true);}
        }
        void Report(string message,bool error)
        {
            Log(message);dashboard.SaveStatus.Text=Lang.Show(message);
            dashboard.Feedback.Text=error?Lang.Show(message):"";
            dashboard.SaveStatus.Foreground=error?DashboardView.Bad:DashboardView.Good;
        }
        void ApplySnapshot(bool repaint=true)
        {
            var session=engine.Snapshot;
            if(session.Generation!=engine.SessionGeneration)return;
            if(session.Attached)
            {
                dashboard.StartPending=false;
                dashboard.DryRunBox.IsChecked=session.DryRun;
            }
            if(!session.Attached&&dashboard.Session.Attached)
                foreach(var row in dashboard.Rows)row.InvalidateSessionActivity();
            dashboard.Session=session;
            foreach(var row in dashboard.Rows)row.FlattenPending=session.Reconciliation.Any(i=>i.AccountKey==row.Name);
            if(repaint)dashboard.UpdateCards();
        }
        bool ChangeLanguage(string code)
        {
            if(!Lang.IsValid(code)||engine.Attached||modal)return false;
            string error;if(!TryCommitAndPersist(out error)){Report(error,true);return false;}
            bool dry=dashboard.DryRunBox.IsChecked==true;
            var ticks=dashboard.Rows.Where(r=>r.Enabled).Select(r=>r.Name).ToArray();
            var names=dashboard.SelectedAccounts().Select(r=>r.Name).ToArray();
            string instrument=dashboard.InstrumentBox.Text;int tab=dashboard.Sections.SelectedIndex,category=dashboard.Categories.SelectedIndex;
            SaveLanguage(code);Lang.Set(code);dashboard=new DashboardView();Content=dashboard;WireDashboard();
            dashboard.DryRunBox.IsChecked=dry;dashboard.InstrumentBox.Text=instrument;
            Refresh();syncNames=CurrentAccountNames();
            foreach(var r in dashboard.Rows)
            {
                if(ticks.Contains(r.Name))r.Enabled=true;
                if(names.Contains(r.Name))dashboard.AccountList.SelectedItems.Add(r);
            }
            dashboard.Sections.SelectedIndex=tab;dashboard.Categories.SelectedIndex=category;
            RedrawLog();ApplySnapshot();
            Log(Lang.F("Language changed to {0}.",Lang.Names[Array.IndexOf(Lang.Codes,code)]));
            return true;
        }
        void Dispatch(Action action) {if(!cleaned)Dispatcher.BeginInvoke(action);}
        string DirectoryPath {get {return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"NinjaTrader 8","templates","KINFXTradeCopier");}}
        string LanguagePath {get{return Path.Combine(DirectoryPath,"language.txt");}}
        string DisplayPrefsPath {get{return Path.Combine(DirectoryPath,"display.json");}}
        int LoadAvgWarnTicks()
        {
            try
            {
                if(!File.Exists(DisplayPrefsPath))return DisplayPrefs.DefaultAvgWarnTicks;
                int n;
                if(DisplayPrefs.TryReadAvgWarnTicks(File.ReadAllText(DisplayPrefsPath),out n))return n;
                Log(PositionConsistency.PrefIgnored);
            }
            catch{Log(PositionConsistency.PrefIgnored);}
            return DisplayPrefs.DefaultAvgWarnTicks;
        }
        // Saved choice wins; otherwise follow the Windows UI language (zh-* / ja / ko, anything else English). A missing or bad file never blocks anything.
        static string LoadLanguage(string path){try{if(File.Exists(path)){string c=File.ReadAllText(path).Trim().ToLowerInvariant();if(Lang.IsValid(c))return c;}}catch{}return Lang.Detect(System.Globalization.CultureInfo.InstalledUICulture.Name,System.Globalization.CultureInfo.CurrentCulture.Name,System.Globalization.CultureInfo.CurrentUICulture.Name);}
        void SaveLanguage(string code){try{Directory.CreateDirectory(DirectoryPath);File.WriteAllText(LanguagePath,code);}catch(Exception ex){Log("Settings NOT saved: "+LogExport.Reason(ex));}}
        string SettingsPath {get {return Path.Combine(DirectoryPath,instanceId+".xml");}}
        string LatchPath {get{return Path.Combine(DirectoryPath,"risk-latches.xml");}}
        void PersistLatch(string account,string reason)
        {
            // Synchronous atomic journal BEFORE the engine continues. Restart/window changes cannot clear this latch.
            try {SettingsStore.SaveLatch(LatchPath,account,reason);}
            catch(Exception ex){engine.GuardedPause();Log("DURABLE LATCH WRITE FAILED: "+account+" / "+LogExport.Reason(ex)+". Entries paused; do not restart until reviewed.");throw;}
        }
        bool latchesUnreadable;
        void MergeLatches()
        {
            try
            {
                foreach(var pair in SettingsStore.ReadLatches(LatchPath))
                {SavedAccount item;if(!saved.TryGetValue(pair.Key,out item))saved[pair.Key]=item=new SavedAccount {Name=pair.Key};item.Latch.Locked=true;item.Latch.Reason=pair.Value;}
            }
            // An unreadable latch file must block Start here. Letting it reach Command's generic catch
            // logged "UI action failed", classified it as Error, sent an email and published the path.
            catch(Exception ex){latchesUnreadable=true;Log("PERSISTENCE ERROR — risk latches unreadable, Start blocked: "+LogExport.Reason(ex));}
        }
        void LoadDefault()
        {
            string index=Path.Combine(DirectoryPath,"last-workspace.xml");
            try {if(File.Exists(index)){var x=XElement.Load(index);string id=(string)x.Attribute("id");Guid g;if(Guid.TryParseExact(id,"N",out g)){string file=Path.Combine(DirectoryPath,id+".xml");if(File.Exists(file)){instanceId=id;ApplyXml(XElement.Load(file));}}}}
            catch(Exception ex){settingsCorrupt=true;Log("Settings index unreadable — Start blocked. "+LogExport.Reason(ex));}
        }
        internal CopyDefaults Defaults=new CopyDefaults();
        internal DisplayPrefs.Settings Display=new DisplayPrefs.Settings();
        void ApplyXml(XElement x)
        {
            var records=SettingsStore.FromXml(x);
            Defaults=SettingsStore.ReadDefaults(x);x=SettingsStore.Session(x);
            Display.ShowCurrency=(bool?)x.Attribute("showCurrency")??true;
            Display.Density=(string)x.Attribute("density")??"Comfortable";
            Display.AvgWarnTicks=avgWarnTicks;
            saved.Clear();foreach(var r in records)saved[r.Name]=r;
            dashboard.InstrumentBox.Text=(string)x.Attribute("instrument")??dashboard.InstrumentBox.Text;
            
            string z=(string)x.Attribute("zone")??"Central Standard Time";TimeZoneInfo.FindSystemTimeZoneById(z);zone=z;
            resetHour=(int?)x.Attribute("resetHour")??17;if(resetHour<0||resetHour>23)throw new InvalidDataException(Lang.T("Reset hour outside 0–23"));
            lastDay=(string)x.Attribute("lastDay")??"";boundaryMode=BoundaryMode.Parse((string)x.Attribute("boundary"));leaderName=(string)x.Attribute("leader")??"";
            // Enabled and pause/arm state are intentionally NOT persisted.
        }
        void Refresh()
        {
            if(engine.Attached){Log("Refresh blocked while managing a session.");return;}
            if(dashboard.Rows.Any(r=>r.HasDraftError)){Log("Correct invalid settings before refreshing accounts.");return;}
            if(loading||modal||dashboard.StartPending)return;loading=true;
            try
            {
                foreach(var r in dashboard.Rows)saved[r.Name]=Record(r);MergeLatches();
                Account[] accounts;lock(Account.All)accounts=Account.All.Where(a=>CopierEngine.Listable(a)).OrderBy(a=>a.Name).ToArray();
                var selected=dashboard.Rows.Where(r=>r.Enabled).Select(r=>r.Account).ToArray();
                dashboard.Rows.Clear();
                foreach(var a in accounts)
                {
                    SavedAccount stored;saved.TryGetValue(a.Name,out stored);
                    dashboard.Rows.Add(new AccountRow {Account=a,Name=a.Name,Role=a.Name==leaderName?"Leader":"Follower",Currency=a.Denomination.ToString(),Connection=a.Connection==null?"Disconnected":a.Connection.Status.ToString(),Status=stored!=null&&stored.Latch.Locked?stored.Latch.Reason:"Disarmed",Settings=WithAlias(stored==null?NewSettingsFor(a):stored.Settings.Clone(),a.Name),Latch=stored==null?new RiskLatch():new RiskLatch {Locked=stored.Latch.Locked,Reason=stored.Latch.Reason}});
                }
                dashboard.OfflineLocks=saved.Values.Where(v=>v.Latch.Locked&&!accounts.Any(a=>a.Name==v.Name))
                    .Select(v=>new AccountRow{Name=v.Name,Role="Follower",Settings=v.Settings.Clone(),Connection="Disconnected",Latch=v.Latch}).ToArray();
                string keep=leaderName;dashboard.LeaderBox.ItemsSource=accounts.Where(CopierEngine.Listable).Select(a=>a.Name).ToArray();if(!string.IsNullOrEmpty(keep)&&accounts.Any(a=>a.Name==keep))dashboard.LeaderBox.SelectedItem=keep;else dashboard.LeaderBox.SelectedIndex=-1;
                foreach(var row in dashboard.Rows)if(selected.Contains(row.Account))row.Enabled=true;
                dashboard.ResortLeaderFirst();RefreshPositionConsistencySafe();
                dashboard.UpdateCards();
            }
            catch(Exception ex){Log("Refresh error: "+LogExport.Detail(ex));}finally{loading=false;}
        }
        RiskSettings NewSettingsFor(Account a){return Defaults.NewAccount();}
        static RiskSettings WithAlias(RiskSettings r,string name){if(string.IsNullOrWhiteSpace(r.Alias))r.Alias=ColumnPrefs.DefaultAlias(name);return r;}
        static SavedAccount Record(AccountRow r) {return new SavedAccount {Name=r.Name,Settings=r.Settings.Clone(),Latch=new RiskLatch {Locked=r.Latch.Locked,Reason=r.Latch.Reason}};}
        XElement Export()
        {
            foreach(var r in dashboard.Rows)saved[r.Name]=Record(r);
            var x=SettingsStore.ToXml(saved.Values,dashboard.InstrumentBox.Text.Trim(),zone,resetHour,Defaults);
            var session=SettingsStore.Session(x);
            x.SetAttributeValue("id",instanceId);session.SetAttributeValue("leader",leaderName);
            session.SetAttributeValue("lastDay",lastDay);session.SetAttributeValue("boundary",boundaryMode);
            session.SetAttributeValue("showCurrency",Display.ShowCurrency);session.SetAttributeValue("density",Display.Density);
            return x;
        }
        internal bool TryCommitAndPersist(out string error,bool background=false)
        {
            if(settingsCorrupt){error="Unreadable settings. Start blocked to preserve the original file.";return false;}
            // Periodic risk checkpoints use accepted settings. Editing an unsaved alert address must
            // neither suppress a high-water update nor pause a running session.
            Func<bool> validate=dashboard.TryCommitSettings;
            if(background)validate=()=>dashboard.Rows.All(r=>!r.HasDraftError&&r.Settings.Valid());
            bool savedOk=SettingsStore.TryCommitAndPersist(validate,()=>{
                SettingsStore.AtomicSave(SettingsPath,Export());
                SettingsStore.AtomicSave(Path.Combine(DirectoryPath,"last-workspace.xml"),new XElement("Last",new XAttribute("id",instanceId)));
            },out error);
            if(!savedOk&&engine.Attached)engine.GuardedPause();
            return savedOk;
        }
        void Persist(){string error;if(!TryCommitAndPersist(out error,true))Log(error);}
        void Log(string message){RecordLog(message,null);}
        void RecordLog(string message,CopierEvent structured)
        {
            Action record=()=>
            {
                var line=structured==null?LogClassifier.Classify(message,dashboard.Rows.Select(r=>r.Name)):LogClassifier.Classify(structured);if(structured==null)line.Time=DateTime.Now;
                if(dashboard.StartPending&&(line.Text.StartsWith("Start refused:",StringComparison.Ordinal)||line.Level=="Error"&&!engine.Attached))
                {dashboard.StartPending=false;dashboard.UpdateCards();}
                if(line.Level=="Error"||line.Text.StartsWith("Start refused:",StringComparison.Ordinal)||line.Text.StartsWith("Stop refused:",StringComparison.Ordinal))
                    dashboard.Feedback.Text=line.MessageText;
                logs.Enqueue(line);while(logs.Count>LogCap)logs.Dequeue();
                dashboard.AddLog(line);AppendDailyFile(line);NotifyFor(line);
            };
            if(closing&&Dispatcher.CheckAccess()){record();return;}
            // Engine worker during close (engine.Dispose runs close() on its own thread): the dispatcher queue is not drained any more,
            // so append the line straight to the daily file. No UI or queue access off the UI thread.
            if(closing){CloseTimeFileLine(message);return;}
            Dispatch(record);
        }
        bool Confirm(string text){return Show(new ConfirmationDialog(text));}
        // A skippable confirmation. When the user turned this kind off (Settings tab, "Ask before") the action goes ahead and the Logs tab says so.
        bool ConfirmScope(string kind,string text)
        {
            askSkipped=LoadAsk(AskPath);
            if(ConfirmPrefs.MustAsk(kind,askSkipped))return Confirm(text);
            Log("Confirmation skipped (turned off on the Settings tab): "+ConfirmPrefs.Label(kind));
            return true;
        }
        HashSet<string> askSkipped;
        string AskPath {get{return Path.Combine(DirectoryPath,"confirm-prefs.txt");}}
        static HashSet<string> LoadAsk(string path){try{if(File.Exists(path))return ConfirmPrefs.Parse(File.ReadAllLines(path));}catch{}return new HashSet<string>(StringComparer.Ordinal);}
        void SetAsk(string kind,bool ask)
        {
            if(!ConfirmPrefs.Known(kind))return;
            askSkipped=LoadAsk(AskPath); // merge with what other tabs saved, never overwrite it with an older copy
            bool changed=ask?askSkipped.Remove(kind):askSkipped.Add(kind);if(!changed){ShowAsk();return;}
            try{Directory.CreateDirectory(DirectoryPath);SettingsStore.AtomicWriteLines(AskPath,ConfirmPrefs.Serialize(askSkipped));Log(ask?"Confirmation turned back on: "+ConfirmPrefs.Label(kind):"Confirmation turned off: "+ConfirmPrefs.Label(kind)+" (Unlock still requires confirmation)");}
            catch(Exception ex){if(ask)askSkipped.Add(kind);else askSkipped.Remove(kind);Log("Settings NOT saved: "+LogExport.Reason(ex));ShowAsk();}
        }
        string ColumnsPath {get{return Path.Combine(DirectoryPath,"columns.txt");}}
        static HashSet<string> LoadColumns(string path){try{return new HashSet<string>(File.ReadAllLines(path).Where(l=>l.StartsWith("show=monitor:",StringComparison.Ordinal)).Select(l=>l.Substring(13)));}catch{return new HashSet<string>();}}
        // Display only: never touches settings, engine or orders. A failed save keeps the on-screen choice for this window and says so.
        void SaveColumns(HashSet<string> visible){try{Directory.CreateDirectory(DirectoryPath);SettingsStore.AtomicWriteLines(ColumnsPath,visible.OrderBy(k=>k).Select(k=>"show=monitor:"+k).ToArray());}catch(Exception ex){Log("Settings NOT saved: "+LogExport.Reason(ex));}}
        void ShowAsk(){foreach(var k in ConfirmPrefs.Kinds){var cb=dashboard.AskBox(k);if(cb!=null)cb.IsChecked=!askSkipped.Contains(k);}}
        void Command(string c)
        {
            dashboard.Feedback.Text="";
            Safe(()=>{
                if(dashboard.StartPending&&c!="stop")return;
                switch(c)
                {
                    case "refresh":Refresh();return;
                    case "pause":engine.GuardedPause();return;
                    case "resume":Resume();return;
                    case "refollow":RefollowClosed();return;
                    case "stop":engine.StopFlat();dashboard.StartPending=false;dashboard.UpdateCards();return;
                    case "start":Start();return;
                    case "flattenSelected":Flatten(dashboard.Highlighted().Where(r=>r.Role!="Leader").ToArray(),ConfirmPrefs.FlattenScope);return;
                    case "flattenManaged":
                        var session=engine.Snapshot;
                        if(session.Attached)Flatten(session.Followers.Select(f=>dashboard.Rows.Single(r=>r.Name==f.Name)).ToArray(),ConfirmPrefs.FlattenScope,true);
                        return;
                    case "alerts":SaveOptions(c);return;
                }
                if(engine.Attached){Report("Stop flat before risk edits. Active engine uses immutable settings snapshots.",true);return;}
                var rows=dashboard.SelectedAccounts();
                switch(c)
                {
                    case "save":case "day":case "defaults": SaveOptions(c);return;
                    case "unlockAll":UnlockAll();return;
                    case "resetOne":ResetBaselines(rows.Length==1?rows:new AccountRow[0]);return;
                    case "resetAll":ResetBaselines(dashboard.Rows.Where(r=>r.Role!="Leader").ToArray());return;
                    case "applyDefaults":
                        rows=rows.Where(r=>r.Role!="Leader").ToArray();
                        RiskSettings value;
                        if(!dashboard.DefaultsForm.TryRead(out value)){Report("Check quantities and limits. Use a decimal point.",true);return;}
                        ApplyChanges(rows,rows.Select(r=>value.ApplyTo(r.Settings)).ToArray(),true);return;
                    case "preset":
                        var preset=dashboard.SelectedPreset;if(preset==null)return;
                        string root=InstrumentText().Split(' ')[0].ToUpperInvariant();
                        ApplyChanges(rows,rows.Select(r=>preset.Apply(r.Settings,root,dashboard.OptionalLoss.IsChecked==true)).ToArray(),true);return;
                }
            });
        }
        void SaveOptions(string kind)
        {
            if(!dashboard.TryCommitSettings()){Report("Check account values, day, drift and alert settings.",true);return;}
            var previousDefaults=Defaults;
            string previousZone=zone,previousMode=boundaryMode,previousDay=lastDay;
            int previousHour=resetHour;bool previousCurrency=Display.ShowCurrency;
            if(kind=="defaults"||kind=="save")Defaults=dashboard.DefaultsForm.Read();
            if(kind=="day"||kind=="save")
            {
                zone=dashboard.ZoneBox.Text.Trim();resetHour=int.Parse(dashboard.HourBox.Text,CultureInfo.InvariantCulture);
                boundaryMode=dashboard.Boundary.SelectedIndex==1?BoundaryMode.Notify:BoundaryMode.Pause;
                lastDay=RiskPolicy.TradingDay(DateTime.UtcNow,zone,resetHour);
            }
            bool alerts=kind=="save"||kind=="alerts";
            if(alerts)Display.ShowCurrency=dashboard.ShowCurrency=dashboard.CurrencyBox.IsChecked==true;
            string error;
            if(!TryCommitAndPersist(out error))
            {
                Defaults=previousDefaults;zone=previousZone;resetHour=previousHour;boundaryMode=previousMode;lastDay=previousDay;
                dashboard.ShowCurrency=Display.ShowCurrency=previousCurrency;
                Report(error,true);return;
            }
            if(alerts)
            {
                int ticks=int.Parse(dashboard.DriftBox.Text,CultureInfo.InvariantCulture);
                DisplayPrefs.SaveAvgWarnTicks(DisplayPrefsPath,ticks);Display.AvgWarnTicks=avgWarnTicks=ticks;
                RefreshPositionConsistencySafe();
                if(!SaveNotify(dashboard.ReadNotify()))return;
            }
            dashboard.UpdateCards();Report("Settings saved.",false);
        }
        void ResetBaselines(AccountRow[] rows)
        {
            if(rows.Length==0||engine.Attached){Report("Select accounts first.",true);return;}
            var inst=Instrument.GetInstrument(InstrumentText(),false);
            if(inst==null||!Confirm(Lang.F("Reset observed P/L baselines on {0}? Locks and high-water marks remain.",inst.FullName)+"\n"+string.Join("\n",rows.Select(r=>r.Name))))return;
            var changes=new List<RiskSettings>();
            foreach(var row in rows)
            {
                var a=row.Account;
                if(!engine.CanUnlock(row.Name)||!CopierEngine.Listable(a)||!CopierEngine.Clean(a,inst))
                {Report("Unlock requires selected instrument flat / no working orders.",true);return;}
                var next=row.Settings.Clone();
                next.Baseline=a.Get(AccountItem.RealizedProfitLoss,a.Denomination)+a.Get(AccountItem.UnrealizedProfitLoss,a.Denomination);
                next.BaselineSet=true;
                changes.Add(next);
            }
            ApplyChanges(rows,changes.ToArray(),false);
        }
        void ApplyChanges(AccountRow[] rows,RiskSettings[] changes,bool ask)
        {
            if(rows.Length==0){Report("Select accounts first.",true);return;}
            if(ask&&!Confirm(Lang.F("Apply changes to {0} accounts?",rows.Length)+"\n"+string.Join("\n",rows.Select(r=>r.Name))))return;
            if(engine.Attached||rows.Any(r=>!dashboard.Rows.Contains(r))||changes.Any(x=>!x.Valid())||!dashboard.TryCommitSettings())
            {Report("Check account values, day, drift and alert settings.",true);return;}
            var originals=rows.Select(r=>r.Settings).ToArray();
            for(int i=0;i<rows.Length;i++)rows[i].Settings=changes[i];
            string error;bool ok=TryCommitAndPersist(out error);
            if(!ok)for(int i=0;i<rows.Length;i++){rows[i].Settings=originals[i];saved[rows[i].Name]=Record(rows[i]);}
            dashboard.RefreshAccountViews();
            dashboard.UpdateCards();Report(ok?"Settings saved.":error,!ok);
        }
        void Edit(AccountRow[] rows,bool batch)
        {
            if(rows.Length==0||!batch&&rows.Length!=1){Report("Select accounts first.",true);return;}
            if(engine.Attached){Report("Stop flat before risk edits. Active engine uses immutable settings snapshots.",true);return;}
            if(batch)
            {
                var dialog=new BulkApplyDialog(rows,dashboard.Rows.FirstOrDefault(r=>r.Role=="Leader"));
                if(Show(dialog))ApplyChanges(rows,dialog.Results,false);
                return;
            }
            var editor=new AccountEditorDialog(rows[0]);
            if(!Show(editor))return;
            if(editor.StateAction=="reset")ResetBaselines(rows);
            else if(editor.StateAction=="unlock")RequestUnlock(rows[0]);
            else ApplyChanges(rows,new[]{editor.Result},false);
        }
        void RequestUnlock(AccountRow row)
        {
            if(row.Latch.Locked&&Confirm(Lang.F("Account {0} remains LOCKED: {1}.\nRequest unlock? This does NOT arm copying; current risk conditions will be rechecked, baseline unchanged.",row.Name,Lang.Show(row.Latch.Reason))))
            {Unlock(row);dashboard.UpdateCards();}
        }
        void Review(ReconciliationItem item)
        {
            var current=engine.Snapshot.Reconciliation.FirstOrDefault(i=>i.RequestId==item.RequestId);
            if(current==null)return;
            var dialog=new ReconciliationDialog(current);
            if(!Show(dialog)||!engine.Snapshot.Reconciliation.Any(i=>i.AccountKey==item.AccountKey&&i.RequestId==item.RequestId))return;
            if(dialog.Verified)engine.AcknowledgeFlattenConfirmed(item.AccountKey);
            else engine.AcknowledgeFlattenAbandoned(item.AccountKey);
        }
        void Start()
        {
            if(dashboard.StartPending||engine.Attached||engine.PendingFlatten){Report("Resolve the active session or pending flatten first.",true);return;}
            if(!dashboard.TryCommitSettings()){Report("Check account values, day, drift and alert settings.",true);return;}
            if(settingsCorrupt){Report("Start blocked: settings persistence error. Review / reset while disarmed.",true);return;}
            var leader=dashboard.Rows.FirstOrDefault(r=>r.Name==(string)dashboard.LeaderBox.SelectedItem);
            if(leader==null){Report("Choose a leader.",true);return;}
            var inst=Instrument.GetInstrument(InstrumentText(),false);if(inst==null){Report("Unknown exact instrument.",true);return;}
            latchesUnreadable=false;MergeLatches();if(latchesUnreadable)return;foreach(var row in dashboard.Rows){SavedAccount stored;if(saved.TryGetValue(row.Name,out stored)&&stored.Latch.Locked)row.Latch=stored.Latch;}
            var selected=dashboard.Rows.Where(r=>r.Enabled&&r!=leader&&!r.Paused).ToArray();if(selected.Length==0){Report("Enable at least one unpaused follower.",true);return;}
            if(selected.Any(r=>!r.Settings.Valid()||r.Latch.Locked)){Report("Invalid finite settings or risk-latched follower. Review Settings / confirmed reset.",true);return;}
            var mode=CaptureMode();
            var settings=selected.Select(r=>r.Settings.Clone()).ToArray();
            var generation=engine.SessionGeneration;
            if(!ConfirmScope(ConfirmPrefs.Start,Lang.F("Start copying to exactly {0} follower account(s) on {1}?\n\n{2}\n\nLocal copier guards only. No adoption; all selected accounts must be flat / no working instrument orders.",selected.Length,inst.FullName,DashboardChoices.StartSummary(leader.Name,inst.FullName,2,selected.Select((r,i)=>new StartSummaryRow{Name=string.IsNullOrEmpty(r.Settings.Alias)?r.Name:r.Settings.Alias+" ("+r.Name+")",Settings=settings[i]}).ToArray(),mode.DryRun))))return;
            if(engine.SessionGeneration!=generation||engine.Attached||!dashboard.Rows.Contains(leader)||
                selected.Any(r=>!dashboard.Rows.Contains(r)||!r.Enabled||r.Latch.Locked))return;
            lock(Account.All)
            {
                if(selected.Concat(new[]{leader}).Any(r=>Account.All.Count(a=>a.Name==r.Name&&CopierEngine.Listable(a))!=1||
                    !Account.All.Contains(r.Account))){Log("Start refused: refresh changed or ambiguous accounts.");return;}
            }
            var locks=SettingsStore.ReadLatches(LatchPath);
            if(selected.Any(r=>locks.ContainsKey(r.Name))){Log("Start refused: risk lock changed during confirmation.");return;}
            // Explicit observed baseline initialization, persisted BEFORE subscriptions can arm.
            foreach(var r in selected)if(!mode.DryRun&&!r.Settings.BaselineSet){double raw=r.Account.Get(AccountItem.RealizedProfitLoss,r.Account.Denomination)+r.Account.Get(AccountItem.UnrealizedProfitLoss,r.Account.Denomination);if(!RiskPolicy.Finite(raw)){Log("Invalid baseline telemetry: "+r.Name);return;}r.Settings.Baseline=raw;r.Settings.BaselineSet=true;}
            string error;if(!TryCommitAndPersist(out error)){Report(error,true);return;}
            var scope=selected.Select((r,i)=>{
                settings[i].Baseline=r.Settings.Baseline;settings[i].BaselineSet=r.Settings.BaselineSet;
                return Tuple.Create(r.Account,settings[i],new RiskLatch{Locked=r.Latch.Locked,Reason=r.Latch.Reason});
            }).ToArray();
            startFollowers=selected.Select(r=>r.Account).ToArray();
            dashboard.StartPending=true;dashboard.UpdateCards();
            try{engine.Start(leader.Account,inst,scope,mode);}
            catch{dashboard.StartPending=false;dashboard.UpdateCards();throw;}
        }
        void Follow(AccountRow row,bool following)
        {
            if(!row.CanFollow){row.SyncFollowing(false,false);return;}
            if(!engine.Attached)return; // Disarmed ticks select scope only, never arm.
            int session=engine.SessionGeneration;
            int request=engine.SetFollowing(row.Name,following);
            if(request<0){row.SyncFollowing(false,false);Log(row.Name+": Follow refused — account outside managed session; stop flat and select scope again.");return;}
            row.TrackFollowRequest(session,request,following);dashboard.UpdateCards();
        }
        void Pause(AccountRow row,bool paused)
        {if(row.Role=="Leader"){Log("Use global guarded pause for leader.");return;}row.Paused=paused;row.Changed();engine.PauseAccount(row.Name,paused);dashboard.UpdateCards();}
        // ---- S1: resume after a pause, trading-day boundary mode, re-follow closed followers ----
        string boundaryMode=BoundaryMode.Pause;
        void Resume()
        {
            if(!engine.CanResume){Log("Resume refused: entries were stopped by a safety block, not by a pause; Stop when flat, then Start.");return;}
            if(!ConfirmScope(ConfirmPrefs.Resume,Lang.T("Resume NEW entries?\n\nEntries the leader opened while paused are NOT copied (no catch-up); only later new entries are. Locked or unticked followers stay as they are.")))
            {Log("Resume cancelled; still paused.");return;}
            engine.ResumeEntries();
        }
        void RefollowClosed()
        {
            if(!engine.Attached)return;
            var followers=dashboard.Rows.Where(r=>r.Role!="Leader").ToArray();
            AccountRow[] rows;
            {
                rows=followers.Where(r=>Refollow.Eligible(r.ExitClosed,r.Enabled||r.FollowPending,r.Latch.Locked,r.Paused,r.Connection=="Connected",r.Position)).ToArray();
                if(rows.Length==0){Log("Re-follow: no closed account is flat, connected and unlocked.");return;}
                if(!ConfirmScope(ConfirmPrefs.Start,Lang.F("Tick {0} closed account(s) again?\n{1}\n\nOnly LATER new entries are copied; nothing is caught up. Each account is checked again (flat, connected, unlocked).",rows.Length,string.Join("\n",rows.Select(r=>r.Alias.Length>0?r.Alias+" ("+r.Name+")":r.Name)))))
                {Log("Re-follow cancelled; nothing changed.");return;}
            }
            foreach(var r in rows){r.Enabled=true;Log("Re-follow: "+r.Name+" — only later new entries are copied.");}
            dashboard.UpdateCards();
        }
        void UnlockAll()
        {
            var locked=dashboard.Rows.Where(r=>r.Role!="Leader"&&r.Latch.Locked).ToArray();
            if(locked.Length==0){Log("Unlock all: no locked account.");return;}
            var inst=Instrument.GetInstrument(InstrumentText(),false);
            if(inst==null){Report("Unknown exact instrument.",true);return;}
            var ok=new List<AccountRow>();var keep=new List<string>();
            foreach(var row in locked)
            {
                string why;
                try
                {
                    var a=row.Account;
                    if(!engine.CanUnlock(row.Name))why="Resolve active session or flatten first";
                    else if(a==null)why="Disconnected";
                    else
                    {
                        bool connected=a.Connection!=null&&a.Connection.Status==ConnectionStatus.Connected;
                        double raw=a.Get(AccountItem.RealizedProfitLoss,a.Denomination)+a.Get(AccountItem.UnrealizedProfitLoss,a.Denomination),equity=a.Get(AccountItem.NetLiquidation,a.Denomination);
                        why=RiskPolicy.UnlockBlock(row.Settings,connected,connected&&CopierEngine.Clean(a,inst),raw-row.Settings.Baseline,equity);
                    }
                }
                catch(Exception ex){why=LogExport.Detail(ex);}
                if(why=="")ok.Add(row);else keep.Add(Lang.F("{0}: {1}",row.Alias.Length>0?row.Alias:row.Name,Lang.Show(why)));
            }
            if(ok.Count==0){Log(Lang.F("Unlock all: nothing can be unlocked yet. Still locked: {0}",string.Join("; ",keep)));return;}
            string text=Lang.F("Unlock {0} account(s)? Each one is flat, connected and no longer at a risk limit:\n{1}\nThis does NOT start copying; tick them again and press Start.",ok.Count,string.Join("\n",ok.Select(r=>r.Name+" — "+Lang.Show(r.Latch.Reason))));
            if(keep.Count>0)text+="\n\n"+Lang.F("Stay locked ({0}):\n{1}",keep.Count,string.Join("\n",keep));
            if(!Confirm(text)){Log("Unlock all cancelled; nothing changed.");return;}
            foreach(var row in ok)Unlock(row);
            Persist();dashboard.UpdateCards();
            if(keep.Count>0)Log(Lang.F("Still locked: {0}",string.Join("; ",keep)));
        }
        void Unlock(AccountRow row)
        {
            try
            {
                var a=row.Account;var inst=Instrument.GetInstrument(InstrumentText(),false);
                if(!engine.CanUnlock(row.Name))
                    throw new InvalidOperationException("Resolve session and pending flatten before unlocking.");
                if(inst==null||!CopierEngine.Clean(a,inst))throw new InvalidOperationException(Lang.T("Unlock requires selected instrument flat / no working orders."));
                double raw=a.Get(AccountItem.RealizedProfitLoss,a.Denomination)+a.Get(AccountItem.UnrealizedProfitLoss,a.Denomination),equity=a.Get(AccountItem.NetLiquidation,a.Denomination);
                if(!RiskPolicy.CanUnlock(row.Settings,raw-row.Settings.Baseline,equity,a.Connection!=null&&a.Connection.Status==ConnectionStatus.Connected))throw new InvalidOperationException(Lang.T("Current telemetry / floor / local high-water still blocks unlock."));
                SettingsStore.RemoveLatch(LatchPath,row.Name);row.Latch=new RiskLatch();row.Status="Disarmed";row.Changed();Persist();Log("Confirmed unlock: "+row.Name+"; still disarmed.");
            }
            catch(Exception ex){Log("Unlock refused: "+LogExport.Detail(ex));}
        }
        void FlatOne(AccountRow row)
        {
            if(dashboard.StartPending||row==null||row.Account==null){Log("Flat: no account.");return;}
            if(row.Role=="Leader"){Log("Flatten the leader separately in NinjaTrader.");return;}
            Flatten(new[]{row},ConfirmPrefs.FlatOne);
        }
        ExecutionMode CaptureMode()
        {return engine.Attached?engine.Mode:new ExecutionMode(dashboard.DryRunBox.IsChecked==true);}
        Account[] startFollowers=new Account[0];
        void Flatten(AccountRow[] rows,string kind,bool managed=false)
        {
            if(rows.Length==0||rows.Any(r=>r.Account==null||r.Role=="Leader")){Report("Select follower accounts to flatten.",true);return;}
            var inst=Instrument.GetInstrument(InstrumentText(),false);
            if(inst==null){Report("Flatten: exact instrument unknown.",true);return;}
            var targets=rows.Select(r=>r.Account).ToArray();
            var mode=CaptureMode();int generation=engine.SessionGeneration;
            bool one=kind==ConfirmPrefs.FlatOne;
            var leader=one?null:dashboard.Rows.FirstOrDefault(r=>r.Role=="Leader");
            var active=engine.Snapshot;
            if(active.Generation!=generation||active.Attached!=engine.Attached)return;
            if(managed&&(!active.Attached||startFollowers.Length!=targets.Length||!startFollowers.All(targets.Contains)))
            {Log("Flatten refused: refresh changed or ambiguous accounts.");return;}
            bool expanded=!one&&rows.Any(r=>!dashboard.IsVisibleRow(r)||!r.Enabled||!active.Followers.Any(t=>t.Name==r.Name));
            bool include=false;
            askSkipped=LoadAsk(AskPath);
            if(expanded||ConfirmPrefs.MustAsk(kind,askSkipped))
            {
                string question=(mode.DryRun?Lang.T("*** DRY RUN: nothing will be sent; decisions are only logged. ***")+"\n\n":"")+
                    Lang.F("Flatten {0} on {1} accounts?",inst.FullName,targets.Length)+"\n"+string.Join("\n",targets.Select(a=>a.Name));
                var dialog=new ConfirmationDialog(question,leader==null?null:leader.Name,true);
                if(!Show(dialog))return;
                include=leader!=null&&dialog.IncludeLeader.IsChecked==true;
            }
            if(include)targets=targets.Concat(new[]{leader.Account}).ToArray();
            if(generation!=engine.SessionGeneration||active.Attached!=engine.Attached||targets.Any(a=>!CopierEngine.Listable(a)))return;
            lock(Account.All)if(targets.Any(a=>!Account.All.Contains(a)||Account.All.Count(x=>x.Name==a.Name&&CopierEngine.Listable(x))!=1))
            {Log("Flatten refused: refresh changed or ambiguous accounts.");return;}
            if(!mode.DryRun)foreach(var r in rows)r.UserFlattened=true;
            if(one)engine.FlattenAccount(targets[0],inst,mode);
            else if(managed)engine.FlattenManagedFollowers(mode,include);
            else engine.FlattenSelected(targets,inst,mode,include);
        }
        bool refreshQueued;
        void QueueSnapshot()
        {
            if(refreshQueued)return;
            refreshQueued=true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{
                refreshQueued=false;
                if(!cleaned)ApplySnapshot();
            }));
        }
        void OnTelemetry(AccountTelemetry t)
        {
            Dispatch(()=>
            {
                var row=dashboard.Rows.FirstOrDefault(r=>r.Name==t.Name);if(row==null)return;
                bool wasLocked=row.Latch.Locked;if(!engine.Attached||!row.ApplyTelemetry(t,engine.SessionGeneration))return;
                QueueSnapshot();
                if(!wasLocked&&row.Latch.Locked)Persist();
            });
        }
        internal static void PollCashBalances(IEnumerable<AccountRow> rows,Func<AccountRow,bool> connected,Func<AccountRow,double> readCash)
        {
            // Display-only polling, independent of the copier's follower telemetry/version fields.
            foreach(var row in rows)
            {
                double cash=double.NaN;
                try {if(connected(row)){double value=readCash(row);if(RiskPolicy.Finite(value))cash=value;}}
                catch { /* Provider read failed: hide old cash immediately, do not change risk/follow state. */ }
                row.CashBalance=cash;row.Changed();
            }
        }
        // Turns "mnq", "MNQZ6", "MNQ1226" into "MNQ 12-26". An explicit month is kept. Unknown text is left as typed and reported; Start still requires an exact instrument NinjaTrader knows.
        string InstrumentText(){var exact=ContractRoll.Normalize(dashboard.InstrumentBox.Text,DateTime.Now);return exact??dashboard.InstrumentBox.Text.Trim();}
        void NormalizeInstrumentBox()
        {
            if(engine.Attached)return;
            string typed=dashboard.InstrumentBox.Text;
            string exact=ContractRoll.Normalize(typed,DateTime.Now);
            if(exact==null){if(!string.IsNullOrWhiteSpace(typed)&&Instrument.GetInstrument(typed.Trim(),false)==null)Log("Instrument \""+typed.Trim()+"\" not recognised. Examples: MNQ, ES 12-26, NQZ6.");return;}
            if(exact!=typed.Trim()){dashboard.InstrumentBox.Text=exact;}
            string root=exact.Split(' ')[0];
            if(InstrumentCatalog.IsEstimated(root,DateTime.Now)&&!estimatedLogged.Contains(root)){estimatedLogged.Add(root);Log(Lang.F("Contract roll date estimated for {0}; check NinjaTrader's Instrument Manager.",root));}
            if(Instrument.GetInstrument(exact,false)==null)Log("Instrument "+exact+" is not available in this NinjaTrader (check the contract month / Instrument Manager).");
        }
        // Recent instrument roots (last 5, most recent first) for the picker. Persisted inside DirectoryPath.
        string RecentPath{get{return Path.Combine(DirectoryPath,"instruments-recent.txt");}}
        string[] LoadRecent()
        {
            try{if(File.Exists(RecentPath))return File.ReadAllLines(RecentPath);}catch{}
            return new string[0];
        }
        void RecordRecent(string instrumentText)
        {
            var root=(instrumentText??"").Trim().Split(' ')[0].Trim().ToUpperInvariant();
            if(!InstrumentCatalog.IsKnown(root))return;
            try
            {
                Directory.CreateDirectory(DirectoryPath);
                var list=new List<string>{root};
                foreach(var line in LoadRecent())
                {
                    var r=(line??"").Trim().ToUpperInvariant();
                    if(r.Length==0||!InstrumentCatalog.IsKnown(r)||r==root||list.Contains(r))continue;
                    list.Add(r);
                    if(list.Count>=5)break;
                }
                SettingsStore.AtomicWriteLines(RecentPath,list.ToArray());
            }
            catch(Exception ex){Log("Settings NOT saved: "+LogExport.Reason(ex));}
        }
        string[] syncNames=new string[0];string syncNoticeKey="";
        // Names of the accounts the dashboard WOULD list right now (same filter as Refresh). Read-only: touches no account state.
        string[] CurrentAccountNames()
        {
            Account[] accounts;lock(Account.All)accounts=Account.All.Where(a=>CopierEngine.Listable(a)).ToArray();
            return accounts.Select(a=>a.Name).ToArray();
        }
        bool EditingNow(){return modal||dashboard.StartPending||dashboard.Rows.Any(r=>r.HasDraftError);}
        void SyncAccounts()
        {
            var diff=AccountSync.Diff(syncNames,CurrentAccountNames());
            var action=AccountSync.Decide(diff,engine.Attached,EditingNow());
            if(action==AccountSyncAction.None){syncNoticeKey="";return;}
            string key=string.Join(",",diff.Added)+"|"+string.Join(",",diff.Removed);
            if(action==AccountSyncAction.Reload){Refresh();syncNames=CurrentAccountNames();syncNoticeKey="";Log("Account list updated: "+(diff.Added.Length>0?"+"+string.Join(", +",diff.Added)+" ":"")+(diff.Removed.Length>0?"-"+string.Join(", -",diff.Removed):"").Trim());return;}
            if(syncNoticeKey!=key){syncNoticeKey=key;Log(action==AccountSyncAction.Notify?"Account list changed ("+(diff.Added.Length>0?"+"+string.Join(", +",diff.Added)+" ":"")+(diff.Removed.Length>0?"-"+string.Join(", -",diff.Removed):"").Trim()+") — not applied while copying. Stop when flat, then the list refreshes.":"Account list changed — will refresh when you finish editing.");}
        }
        string lastDriftError="";
        void RefreshPositionConsistencySafe()
        {
            try{RefreshPositionConsistency();lastDriftError="";}
            catch(Exception ex){if(ex.Message!=lastDriftError){lastDriftError=ex.Message;Log(string.Format(CultureInfo.InvariantCulture,PositionConsistency.DisplayFailed,ex.Message));}}
        }
        void RefreshPositionConsistency()
        {
            DateTime now=DateTime.UtcNow;
            bool contracts=PlatformPositionContract.Ready;
            Instrument inst=null;
            try{inst=Instrument.GetInstrument(InstrumentText(),false);}catch{inst=null;}
            double tick=0;
            bool tickOk=contracts&&inst!=null&&PlatformPositionContract.TryTickSize(inst,out tick);
            string instrumentName=inst==null?"":inst.FullName??"";
            AccountRow leader=null;
            foreach(var row in dashboard.Rows)
            {
                if(row.Role=="Leader")leader=row;
                bool connected=row.Connection=="Connected"||row.Connection=="Synthetic";
                int qty=row.Position;double avg=0;bool hasAvg=false,readOk=false;
                if(contracts&&row.Account!=null&&inst!=null)
                {
                    int platformQty;
                    readOk=PlatformPositionContract.TryRead(row.Account,inst,out platformQty,out avg,out hasAvg);
                    if(readOk)qty=platformQty;
                }
                row.Observe(instrumentName,connected,contracts,readOk,qty,hasAvg,avg,now);
                var managed=engine.Snapshot.Followers.FirstOrDefault(t=>t.Name==row.Name);
                if(managed!=null&&row.ObservedSnap!=null)row.ObservedSnap.PlannedQuantity=managed.Owned;
            }
            foreach(var row in dashboard.Rows)
            {
                string previous=row.ConsistencyStatus;
                PositionConsistencyResult result;
                if(row.Role=="Leader")result=PositionConsistency.LeaderBaseline();
                else if(leader==null||leader.ObservedSnap==null||row.ObservedSnap==null)result=PositionConsistency.NotComparable();
                else result=PositionConsistency.Evaluate(leader.ObservedSnap,row.ObservedSnap,tickOk?tick:0,avgWarnTicks,now,PositionConsistency.ReportGrace);
                row.ApplyConsistency(result);
                if(row.Role!="Leader"&&result.Status==PositionConsistencyStatus.PriceDiverge&&previous!=PositionConsistencyStatus.PriceDiverge.ToString())
                    Log(string.Format(CultureInfo.InvariantCulture,PositionConsistency.Notice,row.Name,result.Badge));
            }
        }
        void Tick()
        {
            try{SyncAccounts();}catch(Exception ex){Log("Account sync error: "+LogExport.Detail(ex));}
            if(engine.Attached||engine.PendingFlatten)engine.Poll();
            ApplySnapshot(false);
            PollCashBalances(dashboard.Rows,
                r=>r.Account!=null&&CopierEngine.Listable(r.Account),
                r=>{var a=r.Account;r.Currency=a.Denomination.ToString();return a.Get(AccountItem.CashValue,a.Denomination);});
            {
                // Qty must show the real signed position for every row this loop owns (the leader, un-ticked accounts, and every account before Start); the engine only publishes ticked followers.
                Instrument qtyInst=null;try{qtyInst=Instrument.GetInstrument(InstrumentText(),false);}catch{}
                foreach(var r in dashboard.Rows.Where(r=>!engine.Attached || r.Role=="Leader" || !r.Enabled))
                {
                    try
                    {
                        var a=r.Account;r.Position=qtyInst==null?0:CopierEngine.Position(a,qtyInst);r.Realized=a.Get(AccountItem.RealizedProfitLoss,a.Denomination);r.Unrealized=a.Get(AccountItem.UnrealizedProfitLoss,a.Denomination);r.Equity=a.Get(AccountItem.NetLiquidation,a.Denomination);r.Sod=a.Get(AccountItem.SodLiquidatingValue,a.Denomination);r.Pnl=r.Realized+r.Unrealized-(r.Settings.BaselineSet?r.Settings.Baseline:0);r.Connection=a.Connection==null?"Disconnected":a.Connection.Status.ToString();r.Changed();
                    }
                    catch(Exception ex){r.Status="Telemetry error";r.Changed();Log(r.Name+": "+LogExport.Detail(ex));}
                }
                RefreshPositionConsistencySafe();
                dashboard.UpdateCards();
            }
            if(engine.Attached&&!engine.DryRun&&++persistTicks>=30){persistTicks=0;Persist();}
            string day=RiskPolicy.TradingDay(DateTime.UtcNow,zone,resetHour);
            if(lastDay.Length==0){lastDay=day;return;}if(day!=lastDay){lastDay=day;if(boundaryMode==BoundaryMode.Notify)Log("Trading-day boundary "+zone+" "+resetHour+":00 (DST aware). Notice only: entries NOT paused. Baseline / latch NOT auto-reset.");else{engine.GuardedPause();Log("Trading-day boundary "+zone+" "+resetHour+":00 (DST aware). New entries paused. Baseline / latch NOT auto-reset. Confirm new baseline and unlock while flat.");}Persist();}
        }
        public bool CanClose() {try{return engine.CanClose();}catch{return false;}}
        protected override string GetHeaderPart(string variable) {return "Dashboard";}
        protected override void Save(XElement element) {string error;if(TryCommitAndPersist(out error))element.Add(Export());else Log(error);}
        protected override void Restore(XElement element)
        {
            try{var x=element.Element("KINFX");if(x==null)return;string id=(string)x.Attribute("id");Guid g;if(Guid.TryParseExact(id,"N",out g))instanceId=id;ApplyXml(x);
                // Disk latch is newer than workspace in many restart scenarios. Merge locks conservatively.
                if(File.Exists(SettingsPath))foreach(var disk in SettingsStore.FromXml(XElement.Load(SettingsPath)))if(disk.Latch.Locked){SavedAccount item;if(saved.TryGetValue(disk.Name,out item))item.Latch=disk.Latch;else saved[disk.Name]=disk;}
                dashboard.Rows.Clear();ShowSettings();Refresh();}
            catch(Exception ex){settingsCorrupt=true;Log("Restore failed — Start blocked: "+LogExport.Reason(ex));}
        }
        public override void Cleanup() {if(cleaned)return;timer.Stop();closing=true;Persist();engine.Dispose();FlushDailyFile();cleaned=true;base.Cleanup();}
    }
    public class KINFXTradeCopierWindowFactory : INTTabFactory
    {
        public NTWindow CreateParentWindow() {return new KINFXTradeCopierWindow();}
        public NTTabPage CreateTabPage(string typeName,bool isNew) {return new KINFXTradeCopierTab();}
    }
}
