using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OurSky.Automation.Execution;

namespace OurSky.ProbeHost;

/// <summary>
/// 探针专用临时窗口（2026-12-29）：测试不再启动/占用记事本，也不写任何文件。
/// 以独立进程（同一探针 exe --window-host）显示一个纯内存 WPF 窗口，测试结束 CloseMainWindow→Kill 清理。
/// 标题不得含 "OurSky"（ListWindows 会跳过含 OurSky 标题的窗口）。
/// </summary>
internal static class ProbeWindowHost
{
    public const string Arg = "--window-host";
    public const string Title = "Probe Test Window";

    public static int Run()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        var window = new Window
        {
            Title = Title,
            Width = 560,
            Height = 420,
            Left = 120,
            Top = 120,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Background = Brushes.White,
            Content = new Border
            {
                Background = Brushes.White,
                Child = new TextBlock
                {
                    Text = "Probe test target (in-memory; no files written)",
                    FontSize = 22,
                    Foreground = Brushes.Black,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            }
        };
        app.Run(window);
        return 0;
    }

    public static Process Start()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Cannot resolve probe executable path.");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, WindowStyle = ProcessWindowStyle.Normal };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            psi.ArgumentList.Add(typeof(ProbeWindowHost).Assembly.Location);
        psi.ArgumentList.Add(Arg);
        return Process.Start(psi) ?? throw new InvalidOperationException("Cannot start probe window host.");
    }

    public static AppWindow? WaitForWindow(Process host, int timeoutMs = 10000)
    {
        var processName = host.ProcessName;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            // FindWindow 按「进程名」匹配，标题用 titleFragment 过滤；不能直接传标题当 appName。
            var window = DesktopController.FindWindow(processName, titleFragment: Title);
            if (window is not null) return window;
            Thread.Sleep(150);
        }
        return null;
    }

    public static void Close(Process? process)
    {
        if (process is null) return;
        try
        {
            if (!process.HasExited)
            {
                try { process.CloseMainWindow(); } catch { }
                if (!process.WaitForExit(2000))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                }
            }
        }
        catch { }
        finally { process.Dispose(); }
    }
}
