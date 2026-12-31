using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

// The offline host builds this with the WPF fixtures, never with broker data.
public static class Screenshots
{
    public static void Save(FrameworkElement body,string path)
    {
        BulkUiTests.Layout(body,1440,900);
        var encoder=new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BulkUiTests.Render(body,1.5)));
        using(var output=File.Create(path))encoder.Save(output);
    }
}
