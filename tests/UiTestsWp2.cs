using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NinjaTrader.NinjaScript.AddOns.Kinfx;
using static BulkUiTests;

public static class UiTestsWp2
{
    static void OneMonitorWithOptionalColumns()
    {
        var v=Sample("en",false);
        Check(v.Sections.Items.Count==3&&v.AccountGrid.Columns.Count==22,"table contract");
        Check(v.AccountGrid.Columns.Count(c=>c.Visibility==Visibility.Visible)==8,"compact default");
        v.ApplyColumns(new HashSet<string>{"Drift","Full Acct","Ratio"});
        Check(v.AccountGrid.Columns.Count(c=>c.Visibility==Visibility.Visible)==11,"optional fields");
        v.Search.Text="0002";Check(v.AccountGrid.Items.Count==1&&v.AccountList.Items.Count==11,"independent settings search");
        v.AccountSearch.Text="0001";Check(v.AccountList.Items.Count==1&&v.AccountGrid.Items.Count==1,"settings search");
    }
    static void DrawerReconciliationAndOfflineLock()
    {
        var v=Sample("en",false,0);
        var offline=Row(3);offline.Latch.Locked=true;offline.Latch.Reason="Disconnected";offline.Connection="Disconnected";
        v.OfflineLocks=new[]{offline};var request=Request();v.Session.Reconciliation=new[]{request};
        ReconciliationItem reviewed=null;v.Reconcile=item=>reviewed=item;
        v.ToggleIssues();Layout(v);
        Check(v.IssuesButton.Content.ToString()=="Issues (2)","offline lock and pending request");
        Click(Visuals<Button>(v).Single(b=>object.Equals(b.Content,"Reconcile")));
        Check(reviewed==request&&!v.StartButton.IsEnabled,"specific request");
        Check(Visuals<TextBlock>(v).Any(t=>t.Text.Contains(offline.Name)),"offline lock context");
    }
    static void EmptyAndLongAccountLists()
    {
        Lang.Set("en");var empty=new DashboardView();Audit(empty,"empty",960,640);
        foreach(var count in new[]{1,5,30,50})
        {
            var v=Sample("en",false,count);
            v.Rows[1].Name=new string('Z',110)+"8112";v.Rows[1].Changed();
            Check(v.Rows[1].DisplayName.EndsWith("8112"),"suffix");
            Layout(v,960,640);Check(v.AccountGrid.Items.Count==count+1,"row count");
        }
    }
    static void InvalidDraftBlocksSaveAndStart()
    {
        var v=Sample("en",false);Check(v.TryCommitSettings(),"valid defaults");
        var ratio=(TextBox)v.DefaultsForm.Inputs["Ratio"];ratio.Text="NaN";
        v.Sections.SelectedIndex=2;v.Sections.SelectedIndex=0;
        bool wrote=false;string error;
        Check(!SettingsStore.TryCommitAndPersist(v.TryCommitSettings,()=>wrote=true,out error)&&!wrote,"invalid draft persisted");
        ratio.Text="1.5";Check(v.TryCommitSettings()&&v.DefaultsForm.Preview.Text.EndsWith("1 / 3 / 7"),"sizing preview");
        try{v.Rows[1].MaxText="-1";}catch(ArgumentException){}
        Check(!v.TryCommitSettings(),"bad row accepted");
        v.Rows[1].MaxText="2";v.HourBox.Text="24";Check(!v.TryCommitSettings(),"invalid day");
        v.HourBox.Text="0";v.DriftBox.Text="101";Check(!v.TryCommitSettings(),"invalid drift");
    }
    static void AlertsAreOptInAndUseSeconds()
    {
        var v=Sample("en",false);
        Check(v.EmailPanel.Visibility==Visibility.Collapsed&&!v.ReadNotify().EmailEnabled,"opt in");
        v.Email.IsChecked=true;Check(v.EmailPanel.Visibility==Visibility.Visible&&!v.TryCommitSettings(),"missing address");
        v.Sound.IsChecked=true;v.EmailBox.Text="demo@example.org";v.CooldownBox.Text="37";
        var prefs=NotifyPrefs.Parse(NotifyPrefs.Serialize(v.ReadNotify()));
        Check(prefs.Enabled&&prefs.SoundEnabled&&prefs.CooldownSeconds==37,"alert roundtrip");
        var now=DateTime.UtcNow;var limiter=new NotifyPrefs.Limiter();var line=new LogLine{Level="Error",Text="error"};
        Check(NotifyPrefs.Decide(prefs,limiter,line,null,now)!=null&&NotifyPrefs.Decide(prefs,limiter,line,null,now.AddSeconds(36))==null&&
            NotifyPrefs.Decide(prefs,limiter,line,null,now.AddSeconds(37))!=null,"second precision");
    }
    static void MonitorSettingsAndDrawerVisualMatrix()
    {
        foreach(var code in Lang.Codes)
        foreach(int width in new[]{960,1160,1280,1440,1920})
        {
            int height=width==960?640:width==1160?760:width==1280?800:width==1440?900:1080;
            var v=Sample(code,true,width==1920?50:10);
            Audit(v,code+" monitor "+width,width,height);
            Check(v.AccountGrid.ActualHeight>=70,"table hidden");
            Check(!Visuals<ScrollBar>(v.AccountGrid).Any(b=>b.Orientation==Orientation.Horizontal&&b.Visibility==Visibility.Visible),"unexpected horizontal scroll");
            v.Session.Reconciliation=new[]{Request()};Click(v.IssuesButton);Check(v.IssuesOpen,"drawer");
            Audit(v,code+" issues",width,height);Click(v.IssuesButton);
            v.Sections.SelectedIndex=1;
            for(int i=0;i<5;i++)
            {
                v.Categories.SelectedIndex=i;Audit(v,code+" settings "+i,width,height);
            }
            v.Email.IsChecked=true;Audit(v,code+" email",width,height);
            v.Categories.SelectedIndex=0;Audit(v,code+" settings revisit",width,height);
        }
    }
}
