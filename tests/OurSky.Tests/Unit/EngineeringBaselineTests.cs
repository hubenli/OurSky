using System.IO;
using System.Reflection;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S3-C：工程基线（.editorconfig / 发布脚本 / .gitignore / LICENSE / CI 工作流）。
/// LICENSE 类型（Apache-2.0）、著作权人（利宇）、CI 平台（GitHub Actions）已经用户确认（2026-12-27）。</summary>
public class EngineeringBaselineTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "OurSky.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    [Fact]
    public void EditorConfig_ExistsWithRootAndDotnetDefaults()
    {
        var path = Path.Combine(RepoRoot(), ".editorconfig");
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("root = true", text, StringComparison.Ordinal);
        Assert.Contains("end_of_line = lf", text, StringComparison.Ordinal);
        Assert.Contains("[*.cs]", text, StringComparison.Ordinal);
        Assert.Contains("charset = utf-8", text, StringComparison.Ordinal);
    }

    [Fact]
    public void GitIgnore_ContainsTmpAndToolOutput()
    {
        var text = File.ReadAllText(Path.Combine(RepoRoot(), ".gitignore"));
        Assert.Contains("tmp/", text, StringComparison.Ordinal);
        Assert.Contains("bin/", text, StringComparison.Ordinal);
        Assert.Contains("obj/", text, StringComparison.Ordinal);
    }

    [Fact]
    public void PublishScript_ExistsAndHasExpectedSteps()
    {
        var path = Path.Combine(RepoRoot(), "tools", "Publish-Release.ps1");
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("dotnet publish", text, StringComparison.Ordinal);
        Assert.Contains("Compress-Archive", text, StringComparison.Ordinal);
        Assert.Contains("VersionPrefix", text, StringComparison.Ordinal);
        Assert.Contains("-SkipTests", text, StringComparison.Ordinal);
        // S4-C 打包：自包含开关、BUILD-INFO.json（含未签名如实标注）。
        Assert.Contains("-SelfContained", text, StringComparison.Ordinal);
        Assert.Contains("BUILD-INFO.json", text, StringComparison.Ordinal);
        Assert.Contains("Get-AuthenticodeSignature", text, StringComparison.Ordinal);
        Assert.Contains("UNSIGNED", text, StringComparison.Ordinal);
    }

    [Fact]
    public void License_IsApache2_WithConfirmedCopyright()
    {
        // 用户 2026-12-27 确认：Apache-2.0，著作权人「利宇」。
        var path = Path.Combine(RepoRoot(), "LICENSE");
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("Apache License", text, StringComparison.Ordinal);
        Assert.Contains("Version 2.0", text, StringComparison.Ordinal);
        Assert.Contains("Copyright 2026 利宇", text, StringComparison.Ordinal);
    }

    [Fact]
    public void CiWorkflow_UsesGitHubActions_AndDoesNotWirePublishRelease()
    {
        // 用户 2026-12-27 确认：CI 用 GitHub Actions；Publish-Release 暂不接。
        var path = Path.Combine(RepoRoot(), ".github", "workflows", "ci.yml");
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("runs-on: windows-latest", text, StringComparison.Ordinal);
        Assert.Contains("dotnet build", text, StringComparison.Ordinal);
        Assert.Contains("dotnet test", text, StringComparison.Ordinal);
        Assert.Contains("--blame-hang-timeout", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Publish-Release", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ProbeScripts_ResolveToolExeByNewest_AndStayV51Compatible()
    {
        // U-2：探针脚本不得再硬编码 bin\Debug exe（x64 构建时那会跑到旧 exe）；改用共享解析器取最新。
        var tools = Path.Combine(RepoRoot(), "tools");
        var helper = File.ReadAllText(Path.Combine(tools, "ProbeTools.ps1"));
        Assert.Contains("Find-OurSkyToolExe", helper, StringComparison.Ordinal);
        Assert.Contains("LastWriteTimeUtc", helper, StringComparison.Ordinal);
        Assert.Contains("bin\\x64\\Debug", helper, StringComparison.Ordinal);
        Assert.Contains("bin\\Debug", helper, StringComparison.Ordinal);

        foreach (var name in new[] { "Run-RealMatrix.ps1", "Run-AgentProbe.ps1", "Run-ComputerProbe.ps1" })
        {
            var path = Path.Combine(tools, name);
            var text = File.ReadAllText(path);
            Assert.Contains("Find-OurSkyToolExe", text, StringComparison.Ordinal);
            Assert.DoesNotContain("\\bin\\Debug\\net10.0-windows10.0.19041.0\\", text, StringComparison.Ordinal);
            // Windows PowerShell 5.1 会把无 BOM 文件当 ANSI 读：探针脚本必须纯 ASCII（可带 UTF-8 BOM）。
            var bytes = File.ReadAllBytes(path);
            var start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
            for (var i = start; i < bytes.Length; i++)
                Assert.True(bytes[i] < 128, $"{name} 含非 ASCII 字节（PS 5.1 会误读）: offset {i}");
        }
    }

    [Fact]
    public void VoiceRealTestRunner_Exists_AndCoversDocs24Phrases()
    {
        var path = Path.Combine(RepoRoot(), "tools", "Run-VoiceRealTest.ps1");
        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("Find-OurSkyToolExe", text, StringComparison.Ordinal);
        Assert.Contains("--save-wav", text, StringComparison.Ordinal);
        Assert.Contains("real-test-table.md", text, StringComparison.Ordinal);
        // mic-probe 无输出/非 0 退出/JSON 解析失败时不得留空：行标 FAILED 并把原因写进备注。
        Assert.Contains("status = 'FAILED'", text, StringComparison.Ordinal);
        Assert.Contains("mic-probe exit=", text, StringComparison.Ordinal);
        Assert.Contains("mic-probe.json 解析失败", text, StringComparison.Ordinal);
        Assert.Contains("$r.notes", text, StringComparison.Ordinal);
        foreach (var phrase in new[]
                 {
                     "打开记事本", "打开微信", "打开浏览器", "最大化窗口", "帮我打开QQ",
                     "停止", "等一下", "把字幕调大", "屏幕上有什么", "在记事本输入你好"
                 })
            Assert.Contains(phrase, text, StringComparison.Ordinal);
    }

    [Fact]
    public void MatrixScript_ParsesDrawJsonString_AndNeverLeavesSummaryBlank()
    {
        // 回归：draw-probe 的 execute.data 是 JSON 字符串；必须 ConvertFrom-Json 再取 changed/drags，
        // 且预期字段为空时标 UNKNOWN（不得静默留空），summary.ok 反映校验结果。
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "Run-RealMatrix.ps1"));
        Assert.Contains("Get-RequiredValue", text, StringComparison.Ordinal);
        Assert.Contains("draw_changed = Get-RequiredValue 'draw.changed'", text, StringComparison.Ordinal);
        Assert.Contains("draw_drags   = Get-RequiredValue 'draw.drags'", text, StringComparison.Ordinal);
        Assert.Contains("UNKNOWN", text, StringComparison.Ordinal);
        Assert.Contains("$summary['ok']", text, StringComparison.Ordinal);
        Assert.Contains("$drawProbe.execute.data = ($drawProbe.execute.data | ConvertFrom-Json)", text, StringComparison.Ordinal);
        // 步骤退出码也进 summary：任一步失败时 ok=false 并列出 failed_steps。
        Assert.Contains("$summary['failed_steps']", text, StringComparison.Ordinal);
        Assert.Contains("steps failed:", text, StringComparison.Ordinal);
        // -SkipDesk 主动跳过 s1probe：对应字段记 SKIPPED（不算 UNKNOWN/失败）。
        Assert.Contains("if ($SkipDesk) { 'SKIPPED' }", text, StringComparison.Ordinal);
        Assert.Contains("skipped      =", text, StringComparison.Ordinal);
    }

    [Fact]
    public void MatrixScript_AbortsBeforeProbes_WhenBuildFails()
    {
        // 回归：build 失败后不得继续跑探针（可能悄悄用到旧 exe），必须写 summary(build/ok=false) 并以构建退出码结束。
        var text = File.ReadAllText(Path.Combine(RepoRoot(), "tools", "Run-RealMatrix.ps1"));
        Assert.Contains("if ($buildExit -ne 0) {", text, StringComparison.Ordinal);
        Assert.Contains("aborting real-machine matrix before probes", text, StringComparison.Ordinal);
        Assert.Contains("unknown = @('build')", text, StringComparison.Ordinal);
        Assert.Contains("exit $buildExit", text, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacyPlaceholderTypes_AreRetired()
    {
        // 零引用死代码清理（见 docs/00 §11.1）：占位实现已删除，用程序集反射确认类型不存在
        // （不扫描源码文本，避免重构/注释改动误报）。
        var assembly = typeof(OurSky.Automation.Execution.ExecutionResult).Assembly;
        var names = assembly.GetTypes().Select(t => t.Name).ToArray();
        Assert.DoesNotContain("NotImplementedScreenCaptureService", names);
        Assert.DoesNotContain("NullVoiceActivityDetector", names);
    }

    [Fact]
    public void LegacyV1ExecutorInterfaces_AreRetired()
    {
        // 零引用死代码清理（见 docs/00 §11.1）：删掉的旧链接口不得回归；仍在用的执行结果类型必须保留。
        var assembly = typeof(OurSky.Automation.Execution.ExecutionResult).Assembly;
        var types = assembly.GetTypes();
        Assert.DoesNotContain(types, t => t.Name == "IActionExecutor" || t.Name == "IResultVerifier");
        Assert.Contains(types, t => t.Name == "ExecutionOutcomeKind" && t.IsEnum);
        Assert.Contains(types, t => t.Name == "ExecutionResult");
    }

    [Fact]
    public void LegacyV1Chain_IsMarkedObsolete_WhileSharedToolsStayClean()
    {
        // P2-B2 第一步（用户 2026-12-27 确认）：旧 v1 链标 [Obsolete]；被 v2 复用的共享工具不标。
        var assembly = typeof(OurSky.Automation.Execution.ExecutionResult).Assembly;
        foreach (var name in new[]
                 {
                     "OurSky.Automation.Execution.AuthorizedTaskRunner",
                     "OurSky.Automation.Execution.TaskAuthorizationController",
                     "OurSky.Automation.Execution.ControlledTestWindow",
                     "OurSky.Automation.Execution.ComputerTaskRunner",
                     "OurSky.Automation.Execution.IComputerPlanner",
                     "OurSky.Automation.Execution.ComputerDecision",
                     "OurSky.Automation.Authorization.InMemoryAuthorizationService"
                 })
        {
            var type = assembly.GetType(name);
            Assert.NotNull(type);
            Assert.NotNull(type!.GetCustomAttribute<ObsoleteAttribute>());
        }
        foreach (var name in new[]
                 {
                     "OurSky.Automation.Execution.ComputerStep",
                     "OurSky.Automation.Execution.ComputerPolicy"
                 })
        {
            var type = assembly.GetType(name);
            Assert.NotNull(type);
            Assert.Null(type!.GetCustomAttribute<ObsoleteAttribute>());
        }
    }

    [Fact]
    public void FloatingBar_IsAlwaysTopmost_AndDraggable()
    {
        // 2026-12-28 用户要求：长条浮窗始终悬浮在最前面，并且可以拖动。
        var desktop = Path.Combine(RepoRoot(), "src", "Desktop");
        foreach (var file in Directory.EnumerateFiles(desktop, "MainWindow*.cs"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("Topmost = false", text, StringComparison.Ordinal);
        }
        var xaml = File.ReadAllText(Path.Combine(desktop, "MainWindow.xaml"));
        Assert.Contains("Topmost=\"True\"", xaml, StringComparison.Ordinal);
        Assert.Contains("MouseLeftButtonDown=\"LiveBar_OnMouseLeftButtonDown\"", xaml, StringComparison.Ordinal);
        var live = File.ReadAllText(Path.Combine(desktop, "MainWindow.Live.cs"));
        Assert.Contains("DragMove()", live, StringComparison.Ordinal);
        Assert.Contains("IsInteractiveSource", live, StringComparison.Ordinal);
    }
}
