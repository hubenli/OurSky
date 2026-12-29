using System.Diagnostics;
using System.IO;
using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

[Collection("RealDesktopApps")]
public class AgentScriptSandboxTests
{
    private static readonly string? Python = ToolLocator.FindPython();
    private static readonly string? Node = ToolLocator.FindNode();

    private static ToolCall Call(string name, object args) => new("s1", name, JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement);

    private sealed class TempRoot : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("oursky-script-").FullName;
        public void Dispose() { try { Directory.Delete(Path, true); } catch { } }
    }

    private static (ToolScheduler Scheduler, ScriptSandboxOptions Options) Build(TempRoot root, TimeSpan? timeout = null, int maxOutput = 65536)
    {
        var options = new ScriptSandboxOptions
        {
            ArtifactRoot = root.Path,
            PythonPath = Python ?? "",
            NodePath = Node ?? "",
            Timeout = timeout ?? TimeSpan.FromSeconds(10),
            MaxOutputChars = maxOutput
        };
        var registry = new ToolRegistry();
        ScriptToolSet.Register(registry, options);
        return (new ToolScheduler(registry), options);
    }

    private static async Task<ToolResult> Run(ToolScheduler scheduler, string name, object args)
        => Assert.Single(await scheduler.RunBatchAsync([Call(name, args)], default));

    [Fact]
    public void Registration_ExposesPythonAndNodeAsSandboxReadOnlyTools()
    {
        using var root = new TempRoot();
        var (scheduler, _) = Build(root);
        var registry = new ToolRegistry(); ScriptToolSet.Register(registry, new ScriptSandboxOptions { ArtifactRoot = root.Path });
        // 脚本会写沙箱目录并可能运行任意标准库代码，风险归类为 StateChanging（不再与只读查询并行）。
        Assert.Equal(ToolRisk.StateChanging, registry.Definitions.Single(d => d.Name == "run_python").Risk);
        Assert.Equal(ToolRisk.StateChanging, registry.Definitions.Single(d => d.Name == "run_node").Risk);
    }

    [Fact]
    public async Task RunPython_ReturnsStdoutExitCodeAndArtifacts()
    {
        if (Python is null) return;
        using var root = new TempRoot();
        var (scheduler, _) = Build(root);
        var code = "import sys\nprint('你好 python')\nopen('artifact.txt','w',encoding='utf-8').write('ok')\n";
        var result = await Run(scheduler, "run_python", new { code });
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Equal(0, result.Data!.Value.GetProperty("exitCode").GetInt32());
        Assert.Contains("你好 python", result.Data!.Value.GetProperty("stdout").GetString());
        var artifacts = result.Data!.Value.GetProperty("artifacts").EnumerateArray().Select(a => a.GetProperty("name").GetString()).ToArray();
        Assert.Contains("artifact.txt", artifacts);
        Assert.DoesNotContain(artifacts, a => a!.Contains(".oursky"));
    }

    [Fact]
    public async Task RunNode_ReturnsStdoutAndArtifacts()
    {
        if (Node is null) return;
        using var root = new TempRoot();
        var (scheduler, _) = Build(root);
        var code = "const fs=require('fs'); console.log('hello node'); fs.writeFileSync('out.txt','node-ok');";
        var result = await Run(scheduler, "run_node", new { code });
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Equal(0, result.Data!.Value.GetProperty("exitCode").GetInt32());
        Assert.Contains("hello node", result.Data!.Value.GetProperty("stdout").GetString());
        var artifacts = result.Data!.Value.GetProperty("artifacts").EnumerateArray().Select(a => a.GetProperty("name").GetString()).ToArray();
        Assert.Contains("out.txt", artifacts);
    }

    [Fact]
    public async Task NonZeroExit_IsFailedWithStderrPreserved()
    {
        if (Python is null) return;
        using var root = new TempRoot();
        var (scheduler, _) = Build(root);
        var code = "import sys\nprint('oops', file=sys.stderr)\nsys.exit(7)\n";
        var result = await Run(scheduler, "run_python", new { code });
        Assert.Equal(ToolOutcome.Failed, result.Outcome);
        Assert.Equal(7, result.Data!.Value.GetProperty("exitCode").GetInt32());
        Assert.Contains("oops", result.Data!.Value.GetProperty("stderr").GetString());
        Assert.Equal("nonzero_exit", result.Error);
    }

    [Fact]
    public async Task Timeout_KillsProcessAndReturnsFailure()
    {
        if (Python is null) return;
        using var root = new TempRoot();
        var (scheduler, _) = Build(root, TimeSpan.FromMilliseconds(300));
        var sw = Stopwatch.StartNew();
        var result = await Run(scheduler, "run_python", new { code = "while True:\n    pass\n" });
        sw.Stop();
        Assert.Equal(ToolOutcome.Failed, result.Outcome);
        Assert.Equal("timeout", result.Error);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"超时未及时终止：{sw.Elapsed}");
    }

    [Fact]
    public async Task OutputOverCap_IsTruncatedAndFlagged()
    {
        if (Python is null) return;
        using var root = new TempRoot();
        var (scheduler, _) = Build(root, maxOutput: 32);
        var result = await Run(scheduler, "run_python", new { code = "print('x' * 500)" });
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        var stdout = result.Data!.Value.GetProperty("stdout").GetString()!;
        Assert.True(stdout.Length <= 32, $"stdout 未截断：{stdout.Length}");
        Assert.True(result.Data!.Value.GetProperty("truncatedStdout").GetBoolean());
    }

    [Fact]
    public async Task Python_SocketCreationIsBlockedOffline()
    {
        if (Python is null) return;
        using var root = new TempRoot();
        var (scheduler, _) = Build(root);
        var code = "import socket\ntry:\n    s = socket.socket()\n    print('NETWORK_ALLOWED')\nexcept PermissionError:\n    print('BLOCKED')\n";
        var result = await Run(scheduler, "run_python", new { code });
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Contains("BLOCKED", result.Data!.Value.GetProperty("stdout").GetString());
        Assert.DoesNotContain("NETWORK_ALLOWED", result.Data!.Value.GetProperty("stdout").GetString());
    }

    [Fact]
    public async Task Python_FileAccessOutsideSandboxIsBlocked()
    {
        if (Python is null) return;
        using var root = new TempRoot();
        var (scheduler, _) = Build(root);
        var code = "try:\n    open(r'C:\\Windows\\win.ini').read()\n    print('FS_ALLOWED')\nexcept PermissionError:\n    print('FS_BLOCKED')\n";
        var result = await Run(scheduler, "run_python", new { code });
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Contains("FS_BLOCKED", result.Data!.Value.GetProperty("stdout").GetString());
        Assert.DoesNotContain("FS_ALLOWED", result.Data!.Value.GetProperty("stdout").GetString());
    }

    [Fact]
    public async Task Node_FileAccessOutsideSandboxIsBlocked()
    {
        if (Node is null) return;
        using var root = new TempRoot();
        var (scheduler, _) = Build(root);
        var code = "try { require('fs').readFileSync('C:/Windows/win.ini'); console.log('FS_ALLOWED'); } catch(e) { console.log('FS_BLOCKED'); }";
        var result = await Run(scheduler, "run_node", new { code });
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Contains("FS_BLOCKED", result.Data!.Value.GetProperty("stdout").GetString());
        Assert.DoesNotContain("FS_ALLOWED", result.Data!.Value.GetProperty("stdout").GetString());
    }

    [Fact]
    public async Task Node_NetConnectIsBlockedOffline()
    {
        if (Node is null) return;
        using var root = new TempRoot();
        var (scheduler, _) = Build(root);
        var code = "try { require('net').connect(80,'127.0.0.1'); console.log('NETWORK_ALLOWED'); } catch(e) { console.log('BLOCKED'); }";
        var result = await Run(scheduler, "run_node", new { code });
        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        Assert.Contains("BLOCKED", result.Data!.Value.GetProperty("stdout").GetString());
        Assert.DoesNotContain("NETWORK_ALLOWED", result.Data!.Value.GetProperty("stdout").GetString());
    }
}

