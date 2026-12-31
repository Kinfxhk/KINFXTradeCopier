using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NinjaTrader.NinjaScript.AddOns.Kinfx;

public static class BulkUiTests
{
    internal static void Check(bool ok,string message){if(!ok)throw new Exception(message);}
    internal static void Click(Button button){button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));}
    internal static IEnumerable<T> Visuals<T>(DependencyObject root) where T:DependencyObject
    {
        if(root is T)yield return (T)root;
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            foreach(var item in Visuals<T>(VisualTreeHelper.GetChild(root,i)))yield return item;
    }
    internal static void Layout(FrameworkElement body,int width=1280,int height=800)
    {
        body.Measure(new Size(width,height));body.Arrange(new Rect(0,0,width,height));body.UpdateLayout();
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ContextIdle,new Action(()=>{}));
        body.UpdateLayout();
    }
    internal static RenderTargetBitmap Render(FrameworkElement body,double scale=1)
    {
        var image=new RenderTargetBitmap((int)Math.Ceiling(body.ActualWidth*scale),(int)Math.Ceiling(body.ActualHeight*scale),
            96*scale,96*scale,PixelFormats.Pbgra32);
        image.Render(body);return image;
    }
    internal static int WhitePx(FrameworkElement body)
    {
        var image=Render(body);int stride=image.PixelWidth*4;var bytes=new byte[stride*image.PixelHeight];
        image.CopyPixels(bytes,stride,0);int white=0;
        for(int i=0;i<bytes.Length;i+=4)if(bytes[i]>=250&&bytes[i+1]>=250&&bytes[i+2]>=250&&bytes[i+3]==255)white++;
        return white;
    }
    internal static void Audit(FrameworkElement body,string context,int w=1280,int h=800)
    {
        Layout(body,w,h);
        Check(WhitePx(body)==0,context+" white pixels");
        foreach(var label in Visuals<TextBlock>(body))
        {
            if(label.ActualWidth<1||label.Text.Length==0)continue;
            bool rendered=true;
            for(DependencyObject p=label;p!=null;p=VisualTreeHelper.GetParent(p))
                if(p is UIElement&&((UIElement)p).Visibility!=Visibility.Visible){rendered=false;break;}
            if(!rendered)continue;
            var probe=new TextBlock{Text=label.Text,FontSize=label.FontSize,FontFamily=label.FontFamily,FontWeight=label.FontWeight,
                FontStyle=label.FontStyle,TextWrapping=label.TextWrapping,Padding=label.Padding};
            probe.Measure(new Size(label.TextWrapping==TextWrapping.NoWrap?double.PositiveInfinity:label.ActualWidth+1,double.PositiveInfinity));
            Check(probe.DesiredSize.Height<=label.ActualHeight+2,context+" clipped height "+label.Text);
            if(label.TextTrimming==TextTrimming.None)
                Check(probe.DesiredSize.Width<=label.ActualWidth+2,context+" clipped width "+label.Text);
        }
        foreach(var b in Visuals<Button>(body))
        {
            if(b.ActualWidth<1||!(b.Content is string))continue;
            var probe=new TextBlock{Text=(string)b.Content,FontSize=b.FontSize,FontFamily=b.FontFamily,FontWeight=b.FontWeight};
            probe.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
            Check(probe.DesiredSize.Width+b.Padding.Left+b.Padding.Right<=b.ActualWidth+2,context+" button "+b.Content);
        }
    }
    internal static AccountRow Row(int index)
    {
        var row=new AccountRow{Name="DEMO-ALPHA-"+index.ToString("D4"),Role=index==0?"Leader":"Follower",
            Connection="Synthetic",Currency="USD",Status=index==0?"Leader":"Active",CashBalance=50000+index*190,
            Pnl=index==2?-165.5:index*45.25,Position=index%3==0?0:1};
        row.Settings=new RiskSettings{Alias=index==0?"North":"Desk "+index.ToString("D2"),Group=index<5?"Alpha":"Beta",
            Target=1100,Loss=500,Ratio=index==2?0.5:1,Baseline=150,BaselineSet=true,HighWater=51000,AutoRefollow=true};
        if(index!=0)row.Enabled=true;
        return row;
    }
    internal static ReconciliationItem Request()
    {
        return new ReconciliationItem{AccountKey="DEMO-ALPHA-0004",InstrumentKey="MNQ 03-27",RequestId="synthetic-004",
            Position=1,Owned=1,WorkingOrders=1,PendingCallbacks=1,State=FlattenState.AcceptanceUnknown,Connected=true,
            Reason="Flatten acceptance unknown"};
    }
    internal static DashboardView Sample(string code,bool attached=true,int count=10)
    {
        Lang.Set(code);var v=new DashboardView(false);
        for(int i=0;i<=count;i++)v.Rows.Add(Row(i));
        v.LeaderBox.ItemsSource=new[]{v.Rows[0].Name};v.LeaderBox.SelectedIndex=0;v.InstrumentBox.Text="MNQ 03-27";
        if(attached)
        {
            var list=v.Rows.Skip(1).Select((r,i)=>{
                r.Paused=i==1;r.Latch.Locked=i==3;r.Latch.Reason=i==3?"Flatten acceptance unknown":"";
                return new AccountTelemetry{Name=r.Name,Following=true,Locked=r.Latch.Locked,Paused=r.Paused,
                    Pnl=r.Pnl,Currency=r.Currency,Position=r.Position,Unprotected=i==3?2:0};
            }).ToArray();
            v.Session=new SessionSnapshot{Attached=true,DryRun=true,State=SessionState.Copying,Active=list.Count(f=>!f.Paused&&!f.Locked),
                Followers=list,Paused=list.Count(f=>f.Paused),Locked=list.Count(f=>f.Locked),FollowerPnl=list.Sum(f=>f.Pnl),
                Reconciliation=new ReconciliationItem[0]};
        }
        if(count>0)v.AccountList.SelectedItem=v.Rows[1];
        for(int i=0;i<15;i++)
        {
            var line=LogClassifier.Classify(new CopierEvent{Timestamp=new DateTime(2026,12,18,9,30,0).AddSeconds(i*21),
                AccountKey=v.Rows[i%v.Rows.Count].Name,Severity=LogClassifier.Levels[i%5],Category="Session",
                Message=new[]{"Settings saved.","Copying","Paused","Locked","Flatten acceptance unknown"}[i%5]});
            v.AddLog(line);
        }
        v.UpdateCards();return v;
    }
    static void CancelKeepsEveryOriginalFieldAndLatch()
    {
        var r=Row(1);r.Latch.Locked=true;var original=r.Settings;
        var d=new AccountEditorDialog(r);
        ((TextBox)d.General.Inputs["Alias"]).Text="Changed";
        ((TextBox)d.Copy.Inputs["Ratio"]).Text="invalid";
        var cancel=Visuals<Button>((FrameworkElement)d.Content);
        Layout((FrameworkElement)d.Content,690,610);
        Click(cancel.Single(b=>b.IsCancel));
        Check(d.Result==null&&d.StateAction==null&&r.Settings==original&&r.Alias!="Changed"&&r.Latch.Locked,"cancel mutated state");
    }
    static void CheckedFieldsOnlyAndNoHistoryOverwrite()
    {
        var a=Row(1);var b=Row(2);b.Settings.Baseline=811;b.Settings.HighWater=60020;b.Latch.Locked=true;b.Latch.Reason="locked";
        var rows=new[]{a,b};var d=new BulkApplyDialog(rows,Row(0));
        Check(!d.Apply.IsEnabled&&d.Form.CheckedFields.Length==0,"bulk opt in");
        d.Form.Gates["Ratio"].IsChecked=true;((TextBox)d.Form.Inputs["Ratio"]).Text="bad";
        Check(!d.Apply.IsEnabled,"invalid patch");
        ((TextBox)d.Form.Inputs["Ratio"]).Text="2.5";
        var next=d.Build(rows);
        Check(d.Apply.IsEnabled&&next.All(s=>s.Ratio==2.5)&&b.Ratio==0.5,"isolated sizing patch");
        Check(next[1].Alias==b.Alias&&next[1].Baseline==811&&next[1].HighWater==60020&&b.Latch.Locked&&b.Latch.Reason=="locked","history");
        Check(next[0].Alias==a.Alias&&next[0].Target==a.Target&&next[0].AutoRefollow,"unchecked values");
    }
    static void AccountAndBulkDialogsAllLocales()
    {
        foreach(var code in Lang.Codes)
        {
            Lang.Set(code);var row=Row(1);var d=new AccountEditorDialog(row);
            for(int i=0;i<4;i++){d.Tabs.SelectedIndex=i;Audit((FrameworkElement)d.Content,code+" editor "+i,680,580);}
            var bulk=new BulkApplyDialog(new[]{row},Row(0));Audit((FrameworkElement)bulk.Content,code+" bulk",680,650);
            var review=new ReconciliationDialog(Request());Audit((FrameworkElement)review.Content,code+" reconciliation",680,552);
            var confirm=new ConfirmationDialog(row.Name,"North",true);Audit((FrameworkElement)confirm.Content,code+" confirmation",650,360);
            Check(confirm.IncludeLeader.IsChecked==false,"leader opt in");
        }
    }
}
