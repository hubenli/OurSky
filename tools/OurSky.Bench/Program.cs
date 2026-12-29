using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using OurSky.Agent;

Console.OutputEncoding = System.Text.Encoding.UTF8;
var outPath = args.FirstOrDefault(a => !a.StartsWith('-')) is { } raw ? raw : null;
if (args.Contains("--help"))
{
    Console.WriteLine("用法: OurSky.Bench [输出JSON路径] [--json] [--indent] [--drawing]");
    Console.WriteLine("无参数时写 stdout（JSON）；指定路径时写文件；无网络、无密钥、无真实桌面副作用。");
    Console.WriteLine("--drawing: P2-B6 手绘固定图纸覆盖率评分（tree/circle/line，离线）。");
    return 0;
}
if (args.Contains("--drawing"))
{
    var report = DrawingBenchmark.Run();
    var drawingJson = DrawingBenchmark.ToJson(report, indented: args.Contains("--indent") || outPath is null);
    if (outPath is not null)
    {
        var drawingFull = Path.GetFullPath(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(drawingFull)!);
        await File.WriteAllTextAsync(drawingFull, drawingJson);
        Console.WriteLine($"json={drawingFull}");
    }
    else Console.WriteLine(drawingJson);
    Console.WriteLine($"drawing mean_coverage={report.MeanCoverage:0.###} passed={report.PassedCount}/{report.Total}");
    return report.PassedCount == report.Total ? 0 : 2;
}
var clock = Stopwatch.StartNew();
var summary = await OfflineBenchmark.RunAsync();
var json = OfflineBenchmark.ToJson(summary, indented: args.Contains("--indent") || outPath is null);
if (outPath is not null)
{
    var full = Path.GetFullPath(outPath);
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    await File.WriteAllTextAsync(full, json);
    Console.WriteLine($"json={full}");
}
else
{
    Console.WriteLine(json);
}
Console.WriteLine($"pass_rate={summary.PassRate:0.###} passed={summary.Passed}/{summary.Total} elapsed_ms={summary.ElapsedMs} " +
                  $"model_calls={summary.ModelCalls} tool_calls={summary.ToolCalls} " +
                  $"prompt_tokens={summary.PromptTokens} completion_tokens={summary.CompletionTokens} " +
                  $"p50_ms={summary.ElapsedP50Ms} p95_ms={summary.ElapsedP95Ms} total_ms={clock.ElapsedMilliseconds}");
return summary.Passed == summary.Total ? 0 : 2;
