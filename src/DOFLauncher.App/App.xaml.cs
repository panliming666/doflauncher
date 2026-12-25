using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DOFLauncher;
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        bool renderSettings = e.Args.Length > 0 && e.Args[0] == "--render-settings";
        Window window = renderSettings ? new SettingsWindow(new DOFLauncher.Core.LauncherSettings(), @"C:\Games\DNF100", Path.Combine(AppContext.BaseDirectory, "launcher.settings.json")) : new MainWindow(e.Args.Contains("--preview")); MainWindow = window;
        if (e.Args.Length >= 2 && (e.Args[0] == "--render" || renderSettings))
        {
            window.Width = e.Args.Length >= 4 ? double.Parse(e.Args[2], System.Globalization.CultureInfo.InvariantCulture) : renderSettings ? 650 : 1180;
            window.Height = e.Args.Length >= 4 ? double.Parse(e.Args[3], System.Globalization.CultureInfo.InvariantCulture) : renderSettings ? 620 : 760;
            Dispatcher.InvokeAsync(() => {
                try {
                    // Desktop hosts may force a physical window size. Exercise requested
                    // WPF layouts explicitly; these are layout renders, not GPU/DPI claims.
                    var content = (FrameworkElement)window.Content;
                    double width = window.Width, height = window.Height;
                    window.Content = null;
                    var renderRoot = new System.Windows.Controls.Border { Width = width, Height = height, Background = window.Background, Padding = content.Margin, Child = content };
                    content.Margin = new Thickness(0);
                    System.Windows.Documents.TextElement.SetFontFamily(renderRoot, window.FontFamily);
                    System.Windows.Documents.TextElement.SetForeground(renderRoot, window.Foreground);
                    renderRoot.Measure(new Size(width, height)); renderRoot.Arrange(new Rect(0, 0, width, height)); renderRoot.UpdateLayout();
                    var image = new RenderTargetBitmap((int)width, (int)height, 96, 96, PixelFormats.Pbgra32);
                    image.Render(renderRoot); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                    using var output = File.Create(e.Args[1]); encoder.Save(output);
                    DOFLauncher.Core.JsonFiles.Write(e.Args[1] + ".json", new { kind = "offscreen-wpf-layout", width, height, windowWidth = window.ActualWidth, windowHeight = window.ActualHeight, dpi = VisualTreeHelper.GetDpi(window).DpiScaleX });
                } finally { Shutdown(); }
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        else window.Show();
    }
}
