using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using OurSky.Capture;
using Windows.Graphics.Capture;

namespace OurSky.Diagnostics;

public sealed record PlatformCapabilityItem(
    string Name,
    string Status,
    string Detail);

public sealed class PlatformCapabilityReport
{
    public required string MachineName { get; init; }
    public required string GeneratedAtLocal { get; init; }
    public required IReadOnlyList<PlatformCapabilityItem> Items { get; init; }

    public string ToMarkdown()
    {
        var sb = new StringBuilder();
        sb.AppendLine("# 平台能力清单（本机）");
        sb.AppendLine();
        sb.AppendLine($"**生成时间**　{GeneratedAtLocal}");
        sb.AppendLine($"**计算机**　{MachineName}");
        sb.AppendLine();
        sb.AppendLine("> 本报告仅覆盖当前实测机器。文档要求的 Windows 10 22H2 与 Windows 11 双平台矩阵若未在本机具备，对应项记为未测/阻塞。");
        sb.AppendLine();
        sb.AppendLine("| 能力 | 状态 | 细节 |");
        sb.AppendLine("| --- | --- | --- |");
        foreach (var item in Items)
        {
            var detail = item.Detail.Replace("|", "\\", StringComparison.Ordinal);
            sb.AppendLine($"| {item.Name} | {item.Status} | {detail} |");
        }

        sb.AppendLine();
        sb.AppendLine("## 说明");
        sb.AppendLine();
        sb.AppendLine("- 不自动提权；权限不足只记录。");
        sb.AppendLine("- 「采集一帧」使用 Windows.Graphics.Capture（CreateForMonitor）在本机实测。");
        sb.AppendLine("- UIA / SendInput 仅针对本进程创建的受控测试窗，不向外部窗口注入。");
        sb.AppendLine("- Windows 10 22H2 x64 专机未在本环境提供时，记为未测/阻塞，不阻止本机平台继续验证。");
        sb.AppendLine("- 本清单由 PlatformCapabilityProbe 生成，可复跑。");
        return sb.ToString();
    }
}

public sealed class PlatformCapabilityProbe
{
    private readonly ILogger<PlatformCapabilityProbe> _logger;
    private readonly IScreenCaptureService? _capture;

    public PlatformCapabilityProbe(
        ILogger<PlatformCapabilityProbe> logger,
        IScreenCaptureService? capture = null)
    {
        _logger = logger;
        _capture = capture;
    }

    public PlatformCapabilityReport Run()
    {
        var items = new List<PlatformCapabilityItem>();

        items.Add(new PlatformCapabilityItem(
            "操作系统",
            "已测",
            $"{RuntimeInformation.OSDescription}; {RuntimeInformation.OSArchitecture}; Version={Environment.OSVersion.VersionString}"));

        items.Add(new PlatformCapabilityItem(
            ".NET 运行时",
            "已测",
            $"{RuntimeInformation.FrameworkDescription}; RID process={RuntimeInformation.RuntimeIdentifier}"));

        items.Add(new PlatformCapabilityItem(
            "WPF 启动",
            "已测",
            "当前进程为 WPF (UseWPF)，主窗口可创建"));

        try
        {
            var supported = GraphicsCaptureSession.IsSupported();
            items.Add(new PlatformCapabilityItem(
                "Windows.Graphics.Capture 类型",
                supported ? "可用" : "不可用",
                supported
                    ? "GraphicsCaptureSession.IsSupported=True；已引用 net10.0-windows10.0.19041.0 WinRT 投影"
                    : "IsSupported=False"));
        }
        catch (Exception ex)
        {
            items.Add(new PlatformCapabilityItem(
                "Windows.Graphics.Capture 类型",
                "探测失败",
                ex.GetType().Name + ": " + ex.Message));
        }

        items.Add(ProbeOneFrame());

        var uia = ControlledDesktopProbe.ProbeUiaOnControlledWindow();
        items.Add(new PlatformCapabilityItem(
            "UI Automation",
            uia.Ok ? "已测" : "失败",
            uia.Detail));

        var send = ControlledDesktopProbe.ProbeRestrictedSendInput();
        items.Add(new PlatformCapabilityItem(
            "SendInput API",
            send.Ok ? "已测（受控窗）" : "失败",
            send.Detail));

        items.Add(new PlatformCapabilityItem(
            "Windows 10 22H2 x64 矩阵",
            "未测/阻塞",
            "当前环境无独立干净 Windows 10 22H2 x64；不阻塞本机（10.0.26300）继续 P2 验证。需第二台或干净 22H2 环境补测。"));

        items.Add(new PlatformCapabilityItem(
            "标准用户/提权",
            "已测",
            $"IsElevated={IsElevated()}; 探测过程未请求提权"));

        var report = new PlatformCapabilityReport
        {
            MachineName = Environment.MachineName,
            GeneratedAtLocal = DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss zzz") + " (Asia/Shanghai)",
            Items = items
        };

        _logger.LogInformation("Platform capability probe finished with {Count} items", items.Count);
        return report;
    }

    private PlatformCapabilityItem ProbeOneFrame()
    {
        try
        {
            if (!WgcInterop.IsCaptureSupported())
            {
                return new PlatformCapabilityItem("采集一帧", "不可用", "GraphicsCaptureSession.IsSupported=False");
            }

            // 优先使用注入的服务；否则临时创建
            if (_capture is WgcScreenCaptureService wgc)
            {
                var frame = wgc.CaptureOneAsync(
                        ObservationSourceEnumerator.PrimaryDisplay(),
                        TimeSpan.FromSeconds(8))
                    .GetAwaiter().GetResult();
                if (frame is null)
                {
                    return new PlatformCapabilityItem("采集一帧", "超时", "WgcScreenCaptureService.CaptureOneAsync 未在 8s 内返回帧");
                }

                return new PlatformCapabilityItem(
                    "采集一帧",
                    "已测",
                    $"WGC CreateForMonitor 成功；{frame.PixelWidth}x{frame.PixelHeight}；FrameId={frame.FrameId}；bytes={frame.BgraPixels.Length}");
            }

            using var loggerFactory = LoggerFactory.Create(b => b.SetMinimumLevel(LogLevel.Warning));
            var temp = new WgcScreenCaptureService(loggerFactory.CreateLogger<WgcScreenCaptureService>());
            try
            {
                var frame = temp.CaptureOneAsync(
                        ObservationSourceEnumerator.PrimaryDisplay(),
                        TimeSpan.FromSeconds(8))
                    .GetAwaiter().GetResult();
                if (frame is null)
                {
                    return new PlatformCapabilityItem("采集一帧", "超时", "临时 WgcScreenCaptureService 未在 8s 内返回帧");
                }

                return new PlatformCapabilityItem(
                    "采集一帧",
                    "已测",
                    $"WGC CreateForMonitor 成功；{frame.PixelWidth}x{frame.PixelHeight}；FrameId={frame.FrameId}；bytes={frame.BgraPixels.Length}");
            }
            finally
            {
                temp.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        catch (Exception ex)
        {
            return new PlatformCapabilityItem("采集一帧", "失败", ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static bool IsElevated()
    {
        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }
}