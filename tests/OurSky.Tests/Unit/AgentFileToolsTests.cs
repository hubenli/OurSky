using System.IO;
using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

public class AgentFileToolsTests
{
    private sealed class TempTree : IDisposable
    {
        public string Root { get; } = Directory.CreateTempSubdirectory("oursky-fs-").FullName;
        public string Allowed => Path.Combine(Root, "allowed");
        public string Outside => Path.Combine(Root, "outside.txt");
        public TempTree()
        {
            Directory.CreateDirectory(Allowed);
            File.WriteAllText(Outside, "outside-secret-content");
        }
        public string P(params string[] parts) => Path.Combine(new[] { Allowed }.Concat(parts).ToArray());
        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch { }
        }
    }

    private static ToolCall Call(string name, object args, string id = "c1")
        => new(id, name, JsonDocument.Parse(JsonSerializer.Serialize(args)).RootElement);

    private static (ToolRegistry Registry, ToolScheduler Scheduler, FileToolOptions Options) Build(TempTree t, Func<ToolCall, CancellationToken, Task<bool>>? confirm = null)
    {
        var options = new FileToolOptions([t.Allowed], [t.Allowed]);
        var registry = new ToolRegistry();
        FileToolSet.Register(registry, options);
        var scheduler = new ToolScheduler(registry, confirm ?? ((_, _) => Task.FromResult(true)));
        return (registry, scheduler, options);
    }

    private static async Task<ToolResult> RunOne(ToolScheduler scheduler, string name, object args)
    {
        var results = await scheduler.RunBatchAsync([Call(name, args)], default);
        return Assert.Single(results);
    }

    [Fact]
    public void Registration_ExposesStructuredTools_WithCorrectRiskClasses()
    {
        var t = new TempTree(); using var _ = t;
        var (registry, _, _) = Build(t);
        var defs = registry.Definitions.ToDictionary(d => d.Name, d => d.Risk);

        Assert.Equal(ToolRisk.ReadOnly, defs["list_dir"]);
        Assert.Equal(ToolRisk.ReadOnly, defs["search_files"]);
        Assert.Equal(ToolRisk.ReadOnly, defs["read_file"]);
        Assert.Equal(ToolRisk.StateChanging, defs["write_new_file"]);
        Assert.Equal(ToolRisk.Irreversible, defs["replace_text"]);
    }

    [Fact]
    public async Task ListDir_ReturnsStructuredEntries()
    {
        var t = new TempTree(); using var _ = t;
        File.WriteAllText(t.P("a.txt"), "abc");
        Directory.CreateDirectory(t.P("sub"));
        File.WriteAllText(t.P("sub", "inner.txt"), "xy");
        var (_, scheduler, _) = Build(t);

        var result = await RunOne(scheduler, "list_dir", new { path = t.Allowed });

        Assert.Equal("c1", result.CallId);
        Assert.Equal("list_dir", result.ToolName);
        var entries = result.Data!.Value.GetProperty("entries").EnumerateArray().Select(e => e.GetProperty("name").GetString()).ToArray();
        Assert.Contains("a.txt", entries);
        Assert.Contains("sub", entries);
        Assert.DoesNotContain("inner.txt", entries); // 非递归默认只列直接子项
    }

    [Fact]
    public async Task ReadFile_ReturnsContentAndTruncationMetadata()
    {
        var t = new TempTree(); using var _ = t;
        File.WriteAllText(t.P("note.txt"), "hello world");
        var (_, scheduler, _) = Build(t);

        var full = await RunOne(scheduler, "read_file", new { path = t.P("note.txt") });
        Assert.Equal(ToolOutcome.Succeeded, full.Outcome);
        Assert.Equal("hello world", full.Data!.Value.GetProperty("content").GetString());
        Assert.False(full.Data!.Value.GetProperty("truncated").GetBoolean());

        var clipped = await RunOne(scheduler, "read_file", new { path = t.P("note.txt"), maxChars = 5 });
        Assert.Equal("hello", clipped.Data!.Value.GetProperty("content").GetString());
        Assert.True(clipped.Data!.Value.GetProperty("truncated").GetBoolean());
    }

    [Fact]
    public async Task SearchFiles_FindsMatchingNames_AndSkipsDeniedCredentialDirectories()
    {
        var t = new TempTree(); using var _ = t;
        File.WriteAllText(t.P("report-2026.txt"), "one");
        File.WriteAllText(t.P("notes.txt"), "two");
        Directory.CreateDirectory(t.P(".ssh"));
        File.WriteAllText(t.P(".ssh", "report-key.txt"), "private");
        var (_, scheduler, _) = Build(t);

        var result = await RunOne(scheduler, "search_files", new { root = t.Allowed, pattern = "report" });

        Assert.Equal(ToolOutcome.Succeeded, result.Outcome);
        var matches = result.Data!.Value.GetProperty("matches").EnumerateArray().Select(x => x.GetString()).ToArray();
        Assert.Contains("report-2026.txt", matches);
        Assert.DoesNotContain(matches, m => m!.Contains("report-key"));
        Assert.DoesNotContain(matches, m => m!.Contains("notes"));
    }

    [Fact]
    public async Task ReadFile_RejectsPathOutsideReadRoots()
    {
        var t = new TempTree(); using var _ = t;
        var (_, scheduler, _) = Build(t);

        var result = await RunOne(scheduler, "read_file", new { path = t.Outside });

        Assert.Equal(ToolOutcome.Failed, result.Outcome);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task ReadFile_RejectsCredentialLikeNamesEvenInsideRoot()
    {
        var t = new TempTree(); using var _ = t;
        File.WriteAllText(t.P(".env"), "SECRET=1");
        File.WriteAllText(t.P("credentials.json"), "{}");
        var (_, scheduler, _) = Build(t);

        Assert.Equal(ToolOutcome.Failed, (await RunOne(scheduler, "read_file", new { path = t.P(".env") })).Outcome);
        Assert.Equal(ToolOutcome.Failed, (await RunOne(scheduler, "read_file", new { path = t.P("credentials.json") })).Outcome);
    }

    [Fact]
    public async Task WriteNewFile_CreatesFile_AndRefusesToOverwriteExisting()
    {
        var t = new TempTree(); using var _ = t;
        var (_, scheduler, _) = Build(t);
        var target = t.P("new.txt");

        var created = await RunOne(scheduler, "write_new_file", new { path = target, content = "first" });
        Assert.Equal(ToolOutcome.Succeeded, created.Outcome);
        Assert.Equal("first", File.ReadAllText(target));

        var overwrite = await RunOne(scheduler, "write_new_file", new { path = target, content = "second" });
        Assert.Equal(ToolOutcome.Failed, overwrite.Outcome);
        Assert.Equal("first", File.ReadAllText(target));
    }

    [Fact]
    public async Task WriteNewFile_RejectsPathOutsideWriteRoots()
    {
        var t = new TempTree(); using var _ = t;
        var (_, scheduler, _) = Build(t);
        var outsideWrite = Path.Combine(t.Root, "evil.txt");

        var result = await RunOne(scheduler, "write_new_file", new { path = outsideWrite, content = "x" });

        Assert.Equal(ToolOutcome.Failed, result.Outcome);
        Assert.False(File.Exists(outsideWrite));
    }

    [Fact]
    public async Task ReplaceText_RequiresUniqueMatch_And_ChangesOnlyAfterConfirmation()
    {
        var t = new TempTree(); using var _ = t;
        File.WriteAllText(t.P("doc.txt"), "hello world");
        var confirmations = 0;
        var (_, scheduler, _) = Build(t, (_, _) => { confirmations++; return Task.FromResult(true); });

        var ok = await RunOne(scheduler, "replace_text", new { path = t.P("doc.txt"), oldText = "world", newText = "there" });
        Assert.Equal(ToolOutcome.Succeeded, ok.Outcome);
        Assert.Equal(1, confirmations);
        Assert.Equal("hello there", File.ReadAllText(t.P("doc.txt")));

        var absent = await RunOne(scheduler, "replace_text", new { path = t.P("doc.txt"), oldText = "missing", newText = "x" });
        Assert.Equal(ToolOutcome.Failed, absent.Outcome);
        Assert.Equal("hello there", File.ReadAllText(t.P("doc.txt")));

        File.WriteAllText(t.P("ambiguous.txt"), "aa");
        var ambiguous = await RunOne(scheduler, "replace_text", new { path = t.P("ambiguous.txt"), oldText = "a", newText = "b" });
        Assert.Equal(ToolOutcome.Failed, ambiguous.Outcome);
        Assert.Equal("aa", File.ReadAllText(t.P("ambiguous.txt")));
    }

    [Fact]
    public async Task ReplaceText_DeniedByConfirmation_DoesNotModifyFile()
    {
        var t = new TempTree(); using var _ = t;
        File.WriteAllText(t.P("doc.txt"), "keep me");
        var (_, scheduler, _) = Build(t, (_, _) => Task.FromResult(false));

        var denied = await RunOne(scheduler, "replace_text", new { path = t.P("doc.txt"), oldText = "keep", newText = "lose" });

        Assert.Equal(ToolOutcome.Denied, denied.Outcome);
        Assert.Equal("keep me", File.ReadAllText(t.P("doc.txt")));
    }
}
