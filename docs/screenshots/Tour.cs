using System;
using System.IO;
using NinjaTrader.NinjaScript.AddOns.Kinfx;

// python -B scripts/offline.py tour --nt-bin "$NT_BIN" [--output directory]
public static class Tour
{
    public static void Render(string directory)
    {
        Directory.CreateDirectory(directory);
        InstrumentCatalog.Now=()=>new DateTime(2026,12,18);
        int count=0;
        foreach(string code in Lang.Codes)
        {
            foreach(string page in new[]{"monitor","settings","logs","issues"})
            {
                var view=BulkUiTests.Sample(code,page!="settings");
                if(page=="settings")view.Sections.SelectedIndex=1;
                if(page=="logs")view.Sections.SelectedIndex=2;
                if(page=="issues")
                {
                    view.Session.State=SessionState.Error;view.Session.Active=0;
                    view.Session.Reconciliation=new[]{BulkUiTests.Request()};view.ToggleIssues();
                }
                Screenshots.Save(view,Path.Combine(directory,"tour-"+page+"-"+code+".png"));
                count++;
            }
        }
        Console.WriteLine("TOUR_OK "+count);
    }
}
