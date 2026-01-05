using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Controls;
using System.IO;

namespace OnvifDiscoverGui;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var win = new MainWindow();
            win.Title = $"ONVIF 设备发现 - {VersionInfo.WithDate}";
            try
            {
                var candidates = new[]{
                    Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico"),
                    Path.Combine(AppContext.BaseDirectory, "Assets", "app.png"),
                    Path.Combine(Environment.CurrentDirectory, "Assets", "app.ico"),
                    Path.Combine(Environment.CurrentDirectory, "Assets", "app.png")
                };
                foreach (var p in candidates)
                {
                    if (!File.Exists(p)) continue;
                    if (Path.GetExtension(p).Equals(".ico", StringComparison.OrdinalIgnoreCase))
                    {
                        using var s = File.OpenRead(p);
                        win.Icon = new WindowIcon(s);
                        break;
                    }
                    else
                    {
                        using var s = File.OpenRead(p);
                        using var bmp = new Avalonia.Media.Imaging.Bitmap(s);
                        win.Icon = new WindowIcon(bmp);
                        break;
                    }
                }
            }
            catch {}
            desktop.MainWindow = win;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
