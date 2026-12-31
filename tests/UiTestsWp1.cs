using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NinjaTrader.NinjaScript.AddOns.Kinfx;
using static BulkUiTests;

public static class UiTestsWp1
{
    static void StandardAndDemoDispatch()
    {
        var live=Sample("en",false);var demo=new DashboardView(true);int count=0;
        live.Command=demo.Command=c=>count++;
        Check(live.StartButton.IsEnabled&&live.DryRunBox.IsEnabled&&live.FlatSelected.IsEnabled,"standard controls");
        Click(live.StartButton);Click(live.FlatSelected);Check(count==2,"real command routing");
        Check(!demo.StartButton.IsEnabled&&!demo.DryRunBox.IsEnabled&&!demo.FlatSelected.IsEnabled,"demo disabled");
        Click(demo.StartButton);Click(demo.FlatSelected);Click(demo.FlatFollowers);Check(count==2,"demo dispatch bypass");
        Check(typeof(DashboardView).GetMember("Show"+"Live").Length==0,"retired selector");
    }
    static void PendingStartFreezesScopeAndMode()
    {
        var v=Sample("en",false);v.StartPending=true;v.UpdateCards();
        Check(!v.StartButton.IsEnabled&&!v.LanguageBox.IsEnabled&&!v.DryRunBox.IsEnabled&&!v.DayDry.IsEnabled,"pending execution controls");
        Check(!v.LeaderBox.IsEnabled&&!v.InstrumentBox.IsEnabled&&!v.FlatSelected.IsEnabled&&v.StopButton.IsEnabled,"pending scope");
        Check(!v.Rows[1].CanTick&&!v.Rows[1].CanEdit,"pending row changes");
        v.StartPending=false;v.UpdateCards();Check(v.Rows[1].CanTick&&v.Rows[1].CanEdit,"request dismissed");
    }
    static void LocalizedPrimaryActionsAndSessionState()
    {
        foreach(var code in Lang.Codes)
        {
            var v=Sample(code);
            foreach(var b in new[]{v.StartButton,v.PauseButton,v.StopButton,v.RefreshButton,v.Picker,v.FlatSelected,v.FlatFollowers})
                Check(b.Content.ToString().Any(char.IsLetter),code+" action has no text");
            Check(!v.DryRunBox.IsEnabled&&!v.StartButton.IsEnabled&&v.FlatFollowers.IsEnabled,"attached state");
            Check(v.StatusText.Text==Lang.T("Copying")&&v.ActiveValue.Text=="8 / 10"&&v.PausedValue.Text=="1 / 1","snapshot counters");
            Check(v.LotsValue.Text=="2"&&v.PnlValue.Text==MonitorSummary.Money(v.Session.FollowerPnl,"USD")&&
                v.Footer.Text.EndsWith(v.PnlValue.Text),"lots and footer");
            v.Session.State=SessionState.Paused;v.Session.CanResume=true;v.Session.Active=0;v.UpdateCards();
            Check(v.PauseButton.Content.ToString()==Lang.T("▶ Resume")&&v.StatusText.Text==Lang.T("Paused")&&v.ActiveValue.Text=="0 / 10","resume");
            v.Session.State=SessionState.Error;v.Session.CanResume=false;v.UpdateCards();
            Check(!v.PauseButton.IsEnabled&&v.StatusText.Text==Lang.T("Error"),"fault");
        }
    }
    static void FrontMonthAndDarkPopups()
    {
        var clock=InstrumentCatalog.Now;
        try
        {
            InstrumentCatalog.Now=()=>new DateTime(2026,12,22);
            foreach(var code in Lang.Codes)
            {
                var v=Sample(code,false);
                v.InstrumentBox.Text="MNQ 12-26";Click(v.UseFront);Check(v.InstrumentBox.Text=="MNQ 03-27","roll");
                var window=new Window{Content=v,Width=960,Height=640,ShowInTaskbar=false,ShowActivated=false};
                try
                {
                    window.Show();window.UpdateLayout();v.LanguageBox.IsDropDownOpen=true;window.UpdateLayout();
                    var popup=(Popup)v.LanguageBox.Template.FindName("PART_Popup",v.LanguageBox);
                    Check(popup!=null&&popup.IsOpen,"picker popup");var body=(FrameworkElement)popup.Child;
                    body.UpdateLayout();Check(WhitePx(body)==0,code+" popup");v.LanguageBox.IsDropDownOpen=false;
                    var menu=ControlFactory.Menu(v.ColumnsButton);
                    ControlFactory.Add(menu,Lang.T("Group"),()=>{});menu.IsOpen=true;menu.UpdateLayout();
                    Check(WhitePx(menu)==0,code+" context menu");menu.IsOpen=false;
                }
                finally{window.Close();}
            }
        }
        finally{InstrumentCatalog.Now=clock;}
    }
}
