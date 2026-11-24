using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;

namespace Jelly3D.Desktop
{
    internal static class Program
    {
        public static string[] StartupArgs { get; private set; } = Array.Empty<string>();
        public static Action<string> OnGlobalError;

        [STAThread]
        public static void Main(string[] args)
        {
            var logPath = Path.Combine(AppPaths.DataDir, "app.log");
            try { File.WriteAllText(logPath, $"=== Jelly3D {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===\n"); } catch { }
            AppLog.Sink = msg =>
            {
                try { File.AppendAllText(logPath, $"{DateTime.Now:HH:mm:ss.fff} {msg}\n"); } catch { }
            };

            // 全局防闪退：捕获未处理异步任务异常与线程异常
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                AppLog.Error("未观察的任务异常：" + e.Exception);
                e.SetObserved();
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                AppLog.Error("未捕获域异常：" + e.ExceptionObject);
            };

            StartupArgs = args ?? Array.Empty<string>();
            try
            {
                BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            }
            catch (Exception ex)
            {
                AppLog.Error("主循环致命异常：" + ex);
            }
        }

        public static AppBuilder BuildAvaloniaApp()
            => AppBuilder.Configure<App>()
                .UsePlatformDetect()
                .With(new Win32PlatformOptions
                {
                    RenderingMode = new[] { Win32RenderingMode.AngleEgl, Win32RenderingMode.Wgl, Win32RenderingMode.Software },
                    CompositionMode = new[] { Win32CompositionMode.WinUIComposition, Win32CompositionMode.DirectComposition, Win32CompositionMode.RedirectionSurface },
                })
                .AfterSetup(_ =>
                {
                    Dispatcher.UIThread.UnhandledException += (_, e) =>
                    {
                        AppLog.Error("UI 线程异常已拦截：" + e.Exception);
                        e.Handled = true;
                        OnGlobalError?.Invoke(e.Exception.Message);
                    };
                })
                .LogToTrace();
    }
}
