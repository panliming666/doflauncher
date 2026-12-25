using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DOFLauncher;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var window = new MainWindow(e.Args.Contains("--preview")); MainWindow = window;
        if (e.Args.Length >= 2 && e.Args[0] == "--render")
        {
            window.Width = e.Args.Length >= 4 ? double.Parse(e.Args[2], System.Globalization.CultureInfo.InvariantCulture) : 1180;
            window.Height = e.Args.Length >= 4 ? double.Parse(e.Args[3], System.Globalization.CultureInfo.InvariantCulture) : 760;
            Dispatcher.InvokeAsync(() => {
                try {
                    // Desktop hosts may force a physical window size. Exercise requested
                    // WPF layouts explicitly; these are layout renders, not GPU/DPI claims.
                    var content = (FrameworkElement)window.Content;
                    double width = window.Width, height = window.Height;
                    window.Content = null;
                    System.Windows.Documents.TextElement.SetFontFamily(content, window.FontFamily);
                    System.Windows.Documents.TextElement.SetForeground(content, window.Foreground);
                    content.Width = width; content.Height = height;
                    content.HorizontalAlignment = HorizontalAlignment.Left; content.VerticalAlignment = VerticalAlignment.Top;
                    content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
                    var image = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
                    image.Render(content); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                    using var output = File.Create(e.Args[1]); encoder.Save(output);
                    DOFLauncher.Core.JsonFiles.Write(e.Args[1] + ".json", new { kind = "offscreen-wpf-layout", width, height, windowWidth = window.ActualWidth, windowHeight = window.ActualHeight, dpi = VisualTreeHelper.GetDpi(window).DpiScaleX });
                } finally { Shutdown(); }
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        else window.Show();
    }
}
