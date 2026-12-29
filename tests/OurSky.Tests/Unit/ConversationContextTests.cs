using System.IO;
using OurSky.Vision;
using Xunit;

namespace OurSky.Tests.Unit;

public class ConversationContextTests
{
    [Fact]
    public void MoreThanFourTurnsRemainAvailableInFull()
    {
        var chat = new RecentConversation();
        for (var i = 1; i <= 10; i++)
            chat.Remember($"第{i}个问题", $"第{i}个回答");

        var history = chat.Turns;
        Assert.True(history.Length > 4);
        Assert.Equal(10, history.Length);
        for (var i = 1; i <= 10; i++)
        {
            Assert.Equal($"第{i}个问题", history[i - 1].Question);
            Assert.Equal($"第{i}个回答", history[i - 1].Answer);
        }
        Assert.False(chat.Context.HasSummary);
    }

    [Fact]
    public void RecentTurnsKeepMoreThanSixHundredCharacters()
    {
        var chat = new RecentConversation();
        var longAnswer = new string('答', 900);
        chat.Remember("长回答", longAnswer);
        Assert.Equal(longAnswer, chat.Turns.Single().Answer);
    }

    [Fact]
    public void EarlyFactSurvivesManyLaterTurnsThroughSummary()
    {
        var chat = new RecentConversation();
        chat.Remember("记住，我的项目代号是青竹计划", "好的，已记住项目代号青竹计划");
        for (var i = 1; i <= 80; i++)
            chat.Remember($"后续问题{i}", $"后续回答{i}");

        var context = chat.Context;
        Assert.True(context.HasSummary);
        Assert.True(context.RecentCount > 4);
        Assert.True(context.RecentCount <= ConversationContext.MaxRecentTurns);
        Assert.Contains("青竹计划", context.Summary);

        var history = chat.Turns;
        Assert.StartsWith("【此前对话摘要】", history[0].Question);
        Assert.Contains("青竹计划", history[0].Question);
        Assert.Contains(history, turn => turn.Question == "后续问题80");
        Assert.DoesNotContain(history.Skip(1), turn => turn.Question.Contains("青竹计划"));
    }

    [Fact]
    public void SummaryStaysBoundedAndKeepsEarliestFactAfterVeryLongConversation()
    {
        var context = new ConversationContext();
        context.Add("我叫小林，住在杭州", "你好，小林");
        for (var i = 1; i <= 600; i++)
            context.Add($"问题{i} " + new string('问', 200), $"回答{i} " + new string('答', 200));

        Assert.True(context.Summary.Length <= ConversationContext.SummaryCharBudget + 200);
        Assert.Contains("小林", context.Summary);
        Assert.Contains("杭州", context.Summary);
        Assert.True(context.RecentCount >= ConversationContext.MinRecentTurns);
        Assert.True(context.RecentTurns.Sum(t => t.Question.Length + t.Answer.Length) <= ConversationContext.RecentCharBudget
            || context.RecentCount == ConversationContext.MinRecentTurns);
    }

    [Fact]
    public void ClearRemovesRecentTurnsAndSummary()
    {
        var chat = new RecentConversation();
        chat.Remember("最早的事实：我喜欢蓝色", "记住了");
        for (var i = 1; i <= 40; i++)
            chat.Remember($"问题{i}", $"回答{i}");
        Assert.True(chat.Context.HasSummary);
        Assert.True(chat.Ask("打开网站", "用哪个浏览器？"));

        chat.Clear();

        Assert.Empty(chat.Turns);
        Assert.False(chat.HasTurns);
        Assert.False(chat.Context.HasAny);
        Assert.False(chat.Context.HasSummary);
        Assert.Equal(0, chat.Context.RecentCount);
        Assert.Equal(0, chat.Context.SummarizedTurns);
        Assert.Null(chat.Pending);
    }

    [Fact]
    public void SecretsAndEmbeddedMediaAreNotRemembered()
    {
        var chat = new RecentConversation();
        chat.Remember("我的密码是 abc12345，key sk-ABCDEFGHIJKLMNOP", "收到 password=hunter2");
        chat.Remember("看图 data:image/png;base64,iVBORw0KGgoAAAANSUhEUg==", "验证码是 998877");
        var all = string.Join("\n", chat.Turns.Select(t => t.Question + t.Answer));
        Assert.DoesNotContain("abc12345", all);
        Assert.DoesNotContain("sk-ABCDEFGHIJKLMNOP", all);
        Assert.DoesNotContain("hunter2", all);
        Assert.DoesNotContain("iVBORw0KGgo", all);
        Assert.DoesNotContain("998877", all);
    }

    [Fact]
    public void RememberingDoesNotWriteAnythingToDisk()
    {
        var roots = new[]
        {
            AppContext.BaseDirectory,
            Environment.CurrentDirectory,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OurSky"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OurSky"),
        }.Where(Directory.Exists).Distinct().ToArray();

        static Dictionary<string, DateTime> Snapshot(string[] roots) => roots
            .SelectMany(root => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            .Distinct()
            .ToDictionary(path => path, File.GetLastWriteTimeUtc);

        var before = Snapshot(roots);
        var chat = new RecentConversation();
        for (var i = 1; i <= 200; i++)
            chat.Remember($"问题{i}", $"回答{i}");
        chat.Clear();
        var after = Snapshot(roots);

        var added = after.Keys.Except(before.Keys).ToArray();
        Assert.Empty(added);
        var changed = after.Where(pair => before.TryGetValue(pair.Key, out var t) && t != pair.Value
            && pair.Key.Contains("conversation", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.Empty(changed);

        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "OurSky.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var source = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Vision", "ConversationContext.cs"));
        foreach (var io in new[] { "File.", "Directory.", "StreamWriter", "FileStream" })
            Assert.DoesNotContain(io, source);
    }
}
