using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using NinjaTrader.NinjaScript.AddOns.Kinfx;
using static BulkUiTests;

public static class UiTestsWp3
{
    static void FilterAndPlainTextUseSameEvents()
    {
        var v=Sample("en");v.Sections.SelectedIndex=2;v.LevelBox.SelectedIndex=5;
        Check(v.FilteredLog.Count()==3&&v.FilteredLog.All(l=>l.Level=="Error"),"severity");
        v.LogAccount.SelectedItem=v.FilteredLog.First().Account;Check(v.FilteredLog.Count()==1,"account");
        v.LogSearch.Text="acceptance";Check(v.FilteredLog.Count()==1,"search");
        v.Plain.IsChecked=true;v.RefreshLog();
        Check(v.LogBox.Text==DashboardView.PrintLine(v.FilteredLog.Single())&&v.LogGrid.Visibility==Visibility.Collapsed,"plain");
        v.LogSearch.Text="no-match";Check(v.LogBox.Text==""&&!v.FilteredLog.Any(),"empty filter");
    }
    static void LogAndPlainTextAllLanguages()
    {
        foreach(var code in Lang.Codes)
        foreach(int w in new[]{960,1280,1920})
        {
            var v=Sample(code);v.Sections.SelectedIndex=2;Audit(v,code+" logs",w,640);
            v.Plain.IsChecked=true;v.RefreshLog();Audit(v,code+" plain",w,640);
            Check(v.LogBox.Text.Length>0,"no text");
        }
    }
    static void HistoryIsBoundedAndClearDropsBothRepresentations()
    {
        var v=Sample("en",false,0);v.AutoScroll.IsChecked=false;
        for(int i=0;i<2005;i++)v.AddLog(new LogLine{Account="Desk",Level="Info",Category="Session",Text=i.ToString()});
        Check(v.FilteredLog.Count()==2000&&v.FilteredLog.First().Text=="5","bounded oldest first");
        bool cleared=false;v.ClearQueue=()=>cleared=true;v.Sections.SelectedIndex=2;Layout(v);
        Click(Visuals<System.Windows.Controls.Button>(v).Single(b=>object.Equals(b.Content,"Clear Log")));
        Check(cleared&&!v.FilteredLog.Any()&&v.LogBox.Text.Length==0,"clear queue");
    }
    static void EventFieldsAndMasking()
    {
        var log=LogClassifier.Classify(new CopierEvent{EventCode=NotifyPrefs.FlattenUnknown,Severity="Error",Category="Order",
            AccountKey="Demo-004",Message="Demo-004 · contact desk@example.org"});
        Check(log.Account=="Demo-004"&&NotifyPrefs.KindOf(log)==NotifyPrefs.FlattenUnknown,"structured event");
        string text=LogExport.Mask(log.Text,new[]{log.Account});
        Check(!text.Contains("Demo-004")&&!text.Contains("@"),"mask");
    }
}
