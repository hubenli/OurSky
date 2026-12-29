using System.Text.Json;

namespace OurSky.Agent;

/// <summary>
/// P2-B6 手绘固定图纸与评分（离线、无真实桌面副作用）：
/// 图纸用与 <c>mouse_strokes</c> 相同的 0..1000 画纸坐标定义（直线 / 圆 / 两层树冠），
/// 把模型实际提交的 pens/strokes 栅格化到同一网格，按「期望图纸像素被落笔覆盖的比例」评分。
/// 只做几何栅格化，不执行脚本、不访问网络、不写产品数据；输出可复跑 JSON 供探针记录。
/// </summary>
internal static class DrawingBenchmark
{
    internal sealed record Figure(string Id, string Title, int GridSize, int Tolerance, (int X, int Y)[][] TargetStrokes);

    internal sealed record Score(string FigureId, int GridSize, double Coverage, int ExpectedPixels, int CoveredPixels, int StrokePixels, bool Passed);

    internal sealed record Report(DateTimeOffset RunAt, string Grid, IReadOnlyList<Score> Scores, double MeanCoverage, int PassedCount, int Total);

    /// <summary>固定图纸（树形与圆）：坐标 0..1000 画纸；每项是一笔折线。</summary>
    public static IReadOnlyList<Figure> FixedFigures()
    {
        // 两层树冠：上层三角 + 下层三角 + 树干；圆用多边形近似（无曲线，便于格点覆盖评分）。
        var tree = new[]
        {
            new[] { (500, 100), (330, 380), (670, 380), (500, 100) },          // 上层树冠
            new[] { (500, 380), (260, 640), (740, 640), (500, 380) },           // 下层树冠
            new[] { (430, 640), (430, 900), (570, 900), (570, 640), (430, 640) } // 树干
        };
        var circle = new[] { Circle(500, 500, 320) };
        var line = new[] { new[] { (100, 800), (900, 800) } };
        return new[]
        {
            new Figure("tree", "两层树冠 + 树干", 256, 6, tree),
            new Figure("circle", "圆", 256, 8, circle),
            new Figure("line", "直线", 256, 3, line)
        };
    }

    private static (int X, int Y)[] Circle(int cx, int cy, int radius, int segments = 72)
    {
        var points = new (int X, int Y)[segments + 1];
        for (var i = 0; i <= segments; i++)
        {
            var angle = 2 * Math.PI * i / segments;
            points[i] = ((int)Math.Round(cx + radius * Math.Cos(angle)), (int)Math.Round(cy + radius * Math.Sin(angle)));
        }
        return points;
    }

    /// <summary>把鼠标笔画栅格化到网格（0..1000 → 0..N-1）；返回 (grid, count)。</summary>
    public static bool[,] Rasterize(IEnumerable<(int X, int Y)[]> strokes, int grid, int tolerance)
    {
        var covered = new bool[grid, grid];
        foreach (var stroke in strokes)
        {
            for (var i = 0; i < stroke.Length; i++)
            {
                var (x0, y0) = ToCell(stroke[i], grid);
                Paint(covered, x0, y0, tolerance);
                if (i + 1 < stroke.Length)
                {
                    var (x1, y1) = ToCell(stroke[i + 1], grid);
                    var steps = Math.Max(Math.Abs(x1 - x0), Math.Abs(y1 - y0));
                    for (var s = 1; s <= steps; s++)
                    {
                        var t = (double)s / steps;
                        Paint(covered, (int)Math.Round(x0 + (x1 - x0) * t), (int)Math.Round(y0 + (y1 - y0) * t), tolerance);
                    }
                }
            }
        }
        return covered;
    }

    private static (int, int) ToCell((int X, int Y) point, int grid)
        => (Math.Clamp(point.X * grid / 1000, 0, grid - 1), Math.Clamp(point.Y * grid / 1000, 0, grid - 1));

    private static void Paint(bool[,] grid, int x, int y, int tolerance)
    {
        var n = grid.GetLength(0);
        for (var dy = -tolerance; dy <= tolerance; dy++)
        for (var dx = -tolerance; dx <= tolerance; dx++)
        {
            var nx = x + dx;
            var ny = y + dy;
            if (dx * dx + dy * dy <= tolerance * tolerance && nx >= 0 && ny >= 0 && nx < n && ny < n)
                grid[nx, ny] = true;
        }
    }

    /// <summary>期望图纸像素中被落笔覆盖的比例（0..1）。</summary>
    public static Score Evaluate(Figure figure, IEnumerable<(int X, int Y)[]> strokes)
    {
        var expected = Rasterize(figure.TargetStrokes, figure.GridSize, figure.Tolerance);
        // 实际落笔同样按图纸容差栅格化：手绘会抖动，要求「落在期望线附近」即算覆盖。
        var actual = Rasterize(strokes, figure.GridSize, figure.Tolerance);
        var expectedCount = 0;
        var covered = 0;
        var actualCount = 0;
        for (var y = 0; y < figure.GridSize; y++)
        for (var x = 0; x < figure.GridSize; x++)
        {
            if (expected[x, y]) expectedCount++;
            if (actual[x, y]) actualCount++;
            if (expected[x, y] && actual[x, y]) covered++;
        }
        var coverage = expectedCount == 0 ? 0 : (double)covered / expectedCount;
        // 覆盖率 ≥ 0.85 视为通过；允许少量手绘抖动。
        return new Score(figure.Id, figure.GridSize, coverage, expectedCount, covered, actualCount, coverage >= 0.85);
    }

    /// <summary>从 mouse_strokes 的参数（pens/strokes）取笔画；格式错误抛 FormatException。</summary>
    public static (int X, int Y)[][] StrokesFromArgs(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object) throw new FormatException("参数必须是对象。");
        if (args.TryGetProperty("pens", out var pens) && pens.ValueKind == JsonValueKind.Array)
        {
            var all = new List<(int X, int Y)[]>();
            foreach (var pen in pens.EnumerateArray())
                all.AddRange(PaintStrokeTool.Parse(pen.GetProperty("strokes")));
            return all.ToArray();
        }
        if (args.TryGetProperty("strokes", out var strokes)) return PaintStrokeTool.Parse(strokes);
        throw new FormatException("缺少 pens 或 strokes。");
    }

    public static Report Run(IReadOnlyList<Figure>? figures = null)
    {
        figures ??= FixedFigures();
        var scores = figures.Select(f => Evaluate(f, f.TargetStrokes)).ToArray();
        return new Report(DateTimeOffset.UtcNow, "0..1000",
            scores, scores.Length == 0 ? 0 : scores.Average(s => s.Coverage),
            scores.Count(s => s.Passed), scores.Length);
    }

    public const string DefaultOutputDir = "tmp/drawing-bench";

    public static string ToJson(Report report, bool indented = true)
        => JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = indented,
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
}
