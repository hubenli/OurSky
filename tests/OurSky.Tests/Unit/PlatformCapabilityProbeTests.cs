using System.IO;
using Microsoft.Extensions.Logging.Abstractions;
using OurSky.Diagnostics;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>平台能力探针会真实启动 WGC 抓屏；见 RealScreenCaptureCollection 说明。</summary>
[Collection("RealScreenCapture")]
public class PlatformCapabilityProbeTests
{
    [Fact]
    public void Run_ReturnsMarkdownWithOsAndRuntime()
    {
        var probe = new PlatformCapabilityProbe(NullLogger<PlatformCapabilityProbe>.Instance);
        var report = probe.Run();
        var md = report.ToMarkdown();
        Assert.Contains("操作系统", md);
        Assert.Contains(".NET 运行时", md);
        Assert.Contains("WPF 启动", md);
        Assert.NotEmpty(report.Items);
    }

    [Fact]
    public void Write_Report_To_TempDirectory_NeverMutatesTrackedDocs()
    {
        var probe = new PlatformCapabilityProbe(NullLogger<PlatformCapabilityProbe>.Instance);
        var report = probe.Run();
        var dir = Directory.CreateTempSubdirectory("oursky-probe-").FullName;
        try
        {
            var path = Path.Combine(dir, "07-平台能力清单-本机.md");
            var before = File.Exists(path) ? File.ReadAllText(path) : null;
            File.WriteAllText(path, report.ToMarkdown(), new System.Text.UTF8Encoding(false));
            Assert.True(File.Exists(path));
            Assert.Null(before);
            // 测试代码不得依赖或覆写仓库内的 docs/07；该文档由显式命令生成。
            Assert.DoesNotContain($"docs{Path.DirectorySeparatorChar}07-平台能力清单-本机.md",
                path, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
