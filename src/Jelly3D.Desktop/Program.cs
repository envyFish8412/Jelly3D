using System;
using System.IO;
using Avalonia;

namespace Jelly3D.Desktop
{
    internal static class Program
    {
        public static string[] StartupArgs { get; private set; } = Array.Empty<string>();

        [STAThread]
        public static void Main(string[] args)
        {
            var logPath = Path.Combine(AppPaths.DataDir, "app.log");
            try { File.WriteAllText(logPath, $"=== Jelly3D {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===\n"); } catch { }
            AppLog.Sink = msg =>
            {
                try { File.AppendAllText(logPath, $"{DateTime.Now:HH:mm:ss.fff} {msg}\n"); } catch { }
            };

            StartupArgs = args ?? Array.Empty<string>();
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }

        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .With(new Win32PlatformOptions
                {
                    RenderingMode = new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software },
                    CompositionMode = new[] { Win32CompositionMode.WinUIComposition, Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface },
                })
                .LogToTrace();
    }
}
