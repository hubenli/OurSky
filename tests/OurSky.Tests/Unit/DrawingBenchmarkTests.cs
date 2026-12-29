using System.Text.Json;
using OurSky.Agent;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>P2-B6：手绘固定图纸与覆盖率评分（离线、可复跑、无桌面副作用）。</summary>
public class DrawingBenchmarkTests
{
    [Fact]
    public void FixedFigures_IncludeTreeCircleLine_WithValidStrokes()
    {
        var figures = DrawingBenchmark.FixedFigures();
        Assert.Equal(new[] { "tree", "circle", "line" }, figures.Select(f => f.Id).ToArray());
        Assert.All(figures, f =>
        {
            Assert.Equal(256, f.GridSize);
            Assert.NotEmpty(f.TargetStrokes);
            Assert.All(f.TargetStrokes, s => Assert.All(s, p =>
            {
                Assert.InRange(p.X, 0, 1000);
                Assert.InRange(p.Y, 0, 1000);
            }));
        });
        var tree = figures.Single(f => f.Id == "tree");
        Assert.Equal(3, tree.TargetStrokes.Length); // 上层树冠 + 下层树冠 + 树干
    }

    [Fact]
    public void Rasterize_CoversLineAndCircle_AndIsBounded()
    {
        var grid = DrawingBenchmark.Rasterize([new[] { (100, 500), (900, 500) }], 256, 1);
        Assert.Equal(256, grid.GetLength(0));
        // 索引约定为 grid[x, y]：横线 y=500→128，x=100..900→25..230
        Assert.True(grid[128, 128]);
        Assert.False(grid[10, 10]);
        // 越界坐标被夹到边界内，不抛异常
        var clamped = DrawingBenchmark.Rasterize([new[] { (-500, -500), (5000, 5000) }], 64, 2);
        Assert.True(clamped[0, 0]);
    }

    [Fact]
    public void Evaluate_PerfectCopy_PassesWithFullCoverage()
    {
        var figure = DrawingBenchmark.FixedFigures().Single(f => f.Id == "line");
        var score = DrawingBenchmark.Evaluate(figure, figure.TargetStrokes);
        Assert.True(score.Passed);
        Assert.Equal(1.0, score.Coverage, 3);
        Assert.True(score.CoveredPixels > 0);
        Assert.True(score.StrokePixels > 0);
    }

    [Fact]
    public void Evaluate_EmptyOrUnrelatedStrokes_FailWithLowCoverage()
    {
        var figure = DrawingBenchmark.FixedFigures().Single(f => f.Id == "line");
        var empty = DrawingBenchmark.Evaluate(figure, []);
        Assert.False(empty.Passed);
        Assert.Equal(0, empty.Coverage);
        var unrelated = DrawingBenchmark.Evaluate(figure, [new[] { (500, 50), (510, 60) }]);
        Assert.False(unrelated.Passed);
        Assert.True(unrelated.Coverage < 0.85);
    }

    [Fact]
    public void Run_ProducesRunnableReport_WithJson()
    {
        var report = DrawingBenchmark.Run();
        Assert.Equal(3, report.Total);
        Assert.Equal(report.Total, report.PassedCount);
        Assert.Equal(1.0, report.MeanCoverage, 3);
        Assert.Equal("0..1000", report.Grid);
        Assert.Equal(3, report.Scores.Count);
        Assert.All(report.Scores, s => Assert.True(s.Passed, s.FigureId));
        var json = DrawingBenchmark.ToJson(report);
        Assert.Contains("\"mean_coverage\"", json);
        Assert.Contains("\"scores\"", json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal(3, doc.RootElement.GetProperty("total").GetInt32());
    }

    [Fact]
    public void StrokesFromArgs_ReadsPensAndStrokes_OtherwiseThrows()
    {
        var pens = JsonSerializer.SerializeToElement(new
        {
            pens = new[] { new { color = "黑色", width = 10, strokes = new[] { "100,100 200,200" } } }
        });
        var strokes = DrawingBenchmark.StrokesFromArgs(pens);
        Assert.Single(strokes);
        Assert.Equal(2, strokes[0].Length);
        var plain = JsonSerializer.SerializeToElement(new { strokes = new[] { "100,100 200,200" } });
        Assert.Single(DrawingBenchmark.StrokesFromArgs(plain));
        Assert.Throws<FormatException>(() => DrawingBenchmark.StrokesFromArgs(JsonSerializer.SerializeToElement(new { })));
    }
}
