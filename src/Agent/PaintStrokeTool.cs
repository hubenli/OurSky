using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using OurSky.Automation.Execution;

namespace OurSky.Agent;

/// <summary>把模型指定的折线映射到画图实时画布。只通过 Windows 指针输入留下笔迹。</summary>
internal sealed class PaintStrokeTool(WindowsGuiBackend gui) : IToolExecutor
{
    private static readonly string[] Palette = ["黑色","灰色","深红色","红色","橙色","黄色","绿色","青绿","靛蓝色","紫色",
        "白色","浅灰","褐色","玫瑰红","金色","浅黄色","酸橙色","淡青绿色","蓝灰色","淡紫色"];

    public void Register(ToolRegistry registry)
    {
        var group = new
        {
            type = "object", additionalProperties = false, required = new[] { "color", "width", "strokes" },
            properties = new
            {
                color = new { type = "string", @enum = Palette },
                width = new { type = "integer", minimum = 1, maximum = 50, description = "轮廓 10..16、点缀 22..38" },
                strokes = new { type = "array", minItems = 1, maxItems = 32, items = new { type = "string" },
                    description = "每个字符串是一笔鼠标轨迹，如 [\"100,200 300,400 450,300\",\"500,500\"]。单个点表示点按一下。闭合需回到首点。" }
            }
        };
        var schema = JsonSerializer.SerializeToElement(new {
            type = "object", additionalProperties = false, required = new[] { "pens" },
            properties = new { pens = new { type = "array", items = group, minItems = 1, maxItems = 16,
                description = "按绘制先后提交完整的多色笔画，每组共用一种颜色和粗细。最多80笔400点。" } }
        });
        registry.Register(new ToolDefinition("mouse_strokes",
            "在 Windows 画图空白画布中实际移动鼠标，自动点选色板和调笔宽，逐笔按住左键拖动。一次传入完整多色构图。坐标相对于画布中央最大内接正方形，左上0,0，中心500,500，右下1000,1000，非整屏。只描线，不自动填色。",
            ToolRisk.StateChanging, schema,
            NeedsObservation: true, ObservationHint: "see_screen", ProducesDrawing: true), this);
    }

    internal static (int X, int Y)[][] Parse(JsonElement strokes)
    {
        if (strokes.ValueKind != JsonValueKind.Array || strokes.GetArrayLength() is < 1 or > 32)
            throw new FormatException("strokes 必须为 1..32 个字符串。");
        var paths = new List<(int X, int Y)[]>();
        var count = 0;
        foreach (var stroke in strokes.EnumerateArray())
        {
            if (stroke.ValueKind != JsonValueKind.String || stroke.GetString() is not { Length: <= 5000 } text)
                throw new FormatException("每笔是字符串。");
            var coords = text.Split([',', ' ', '\t', '\n', '\r', ';', '，'], StringSplitOptions.RemoveEmptyEntries);
            count += coords.Length / 2;
            if (count > 400 || coords.Length < 2 || coords.Length % 2 != 0) throw new FormatException("每笔至少一对坐标，每组最多400点。");
            var path = new List<(int X, int Y)>(coords.Length / 2);
            for (int i = 0; i < coords.Length; i += 2)
            {
                if (!int.TryParse(coords[i], out var x) || !int.TryParse(coords[i+1], out var y) ||
                    x is < 0 or > 1000 || y is < 0 or > 1000) throw new FormatException("请使用 0..1000 的整数坐标。");
                // 模型偶尔把同一坐标重复写出；连续重复点不产生可见线段，只会白等鼠标插值。
                if (path.Count == 0 || path[^1] != (x, y)) path.Add((x, y));
            }
            paths.Add(path.ToArray());
        }
        return paths.ToArray();
    }

    internal static (int X, int Y) Map(Rect bounds, (int X, int Y) point)
    {
        var size = Math.Min(bounds.Width, bounds.Height) * 0.90;
        return ((int)Math.Round(bounds.X + bounds.Width / 2 + (point.X-500) * size / 1000),
                (int)Math.Round(bounds.Y + bounds.Height / 2 + (point.Y-500) * size / 1000));
    }

    internal sealed record PenGroup(string Color, int Width, (int X,int Y)[][] Paths);

    internal static PenGroup[] ParseGroups(JsonElement args)
    {
        var pens = args.GetProperty("pens");
        if (pens.ValueKind != JsonValueKind.Array || pens.GetArrayLength() is < 1 or > 16)
            throw new FormatException("pens 需要 1..16 组。");
        var groups = pens.EnumerateArray().Select(p =>
        {
            var color = p.GetProperty("color").GetString()?.Trim() switch
            {
                "棕色" or "棕褐色" => "褐色",
                "蓝色" or "钴蓝色" or "鈷蓝色" => "靛蓝色",
                "青绿色" => "青绿",
                "浅灰色" => "浅灰",
                "粉红色" or "粉色" => "玫瑰红",
                var name => name
            };
            var width = p.GetProperty("width").GetInt32();
            if (width is < 1 or > 50) throw new FormatException("笔宽限制 1..50。");
            if (color == null || !Palette.Contains(color))
                throw new FormatException($"无此颜色「{color}」。请只使用：{string.Join("、", Palette)}。");
            return new PenGroup(color, width, Parse(p.GetProperty("strokes")));
        }).ToArray();
        var paths = groups.SelectMany(g => g.Paths).ToArray();
        if (paths.Length > 80 || paths.Sum(p => p.Length) > 400 ||
            paths.Sum(path => path.Zip(path.Skip(1), (a,b) => Math.Max(Math.Abs(a.X-b.X),Math.Abs(a.Y-b.Y))).Sum()) > 35000)
            throw new FormatException("本批鼠标轨迹过长，请拆分。");
        return groups;
    }

    // 只读模型轨迹上的少量像素，避免把系统接受输入误判为画图已落笔。
    private static uint[] Sample((int X, int Y)[] points)
    {
        var dc = GetDC(0);
        if (dc == 0) throw new InvalidOperationException("无法核对画布像素。");
        try
        {
            var pixels = points.Select(p => GetPixel(dc, p.X, p.Y)).ToArray();
            if (pixels.Contains(uint.MaxValue)) throw new InvalidOperationException("画布超出可见区域。");
            return pixels;
        }
        finally { ReleaseDC(0, dc); }
    }

    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern uint GetPixel(nint dc, int x, int y);

    public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        int done = 0, drags = 0;
        try
        {
            var groups = ParseGroups(call.Arguments);
            var target = await gui.TargetAsync(token);
            if (!InstalledApps.Matches("画图", Path.GetFileName(target.Path))) throw new InvalidOperationException("前台不是 Windows 画图。");
            var root = AutomationElement.FromHandle(target.Handle);
            var canvas = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "image"));
            if (canvas == null || canvas.Current.IsOffscreen) throw new InvalidOperationException("未找到画图画布，请看屏重新定位。");
            var bounds = canvas.Current.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Width < 160 || bounds.Height < 160 || !double.IsFinite(bounds.Width + bounds.Height))
                throw new InvalidOperationException("画布不可见或太小。");
            var tool = canvas.Current.Name;
            if (!tool.Contains("画笔") && !tool.Contains("Brush", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"请先选中画笔，当前：{tool}");
            var size = root.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Slider),
                new PropertyCondition(AutomationElement.NameProperty, "大小")));
            if (size == null || !size.TryGetCurrentPattern(RangeValuePattern.Pattern, out var value))
                throw new InvalidOperationException("请先选择画笔，未找到粗细滑块。");
            var slider = (RangeValuePattern)value;
            bool Valid() => gui.Valid(target);
            void Check()
            {
                token.ThrowIfCancellationRequested();
                if (!Valid() || canvas.Current.BoundingRectangle != bounds || canvas.Current.Name != tool)
                    throw new InvalidOperationException("窗口、画布或画笔改变，请看屏检查。");
            }
            var samples = groups.SelectMany(g => g.Paths).Select(path =>
            {
                if (path.Length == 1) return Map(bounds, path[0]);
                var segment = path.Zip(path.Skip(1)).MaxBy(s =>
                    Math.Max(Math.Abs(s.First.X - s.Second.X), Math.Abs(s.First.Y - s.Second.Y)));
                return Map(bounds, ((segment.First.X + segment.Second.X) / 2, (segment.First.Y + segment.Second.Y) / 2));
            }).ToArray();
            var before = Sample(samples);
            string? activeColor = null;
            int? activeWidth = null;
            foreach (var (color,width,paths) in groups)
            {
                var penChanged = activeColor != color || activeWidth != width;
                if (penChanged) Check();
                if (activeWidth != width)
                {
                    slider.SetValue(Math.Clamp(width, slider.Current.Minimum, slider.Current.Maximum));
                    await Task.Delay(75, token);
                    Check();
                    activeWidth = width;
                }
                if (activeColor != color)
                {
                    var swatch = root.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ListItem),
                        new PropertyCondition(AutomationElement.NameProperty, color),
                        new PropertyCondition(AutomationElement.IsOffscreenProperty, false)));
                    if (swatch == null) throw new InvalidOperationException("当前没有对应颜色，请展开色板。");
                    var box = swatch.Current.BoundingRectangle;
                    var cx = (int)(box.Left + box.Width/2);
                    var cy = (int)(box.Top + box.Height/2);
                    Check();
                    await WindowsComputerDriver.InspectHitAsync(target, cx, cy, WindowsComputerDriver.InspectHitTimeout, token).ConfigureAwait(false);
                    MouseInjector.Click(cx, cy, "Click", token, Valid);
                    await Task.Delay(150, token);
                    activeColor = color;
                }
                Check();
                var first = penChanged;
                foreach (var points in paths)
                {
                    var path = points.Select(p => Map(bounds,p)).ToArray();
                    Check();
                    await WindowsComputerDriver.InspectHitAsync(target, path[0].X, path[0].Y, WindowsComputerDriver.InspectHitTimeout, token).ConfigureAwait(false);
                    // 画图切换色板后会吞掉首次按下。在本笔起点获取焦点，不在画稿外试笔。
                    if (first)
                    {
                        MouseInjector.Click(path[0].X, path[0].Y, "Click", token, Valid);
                        await Task.Delay(90, token);
                        Check();
                        first = false;
                    }
                    if (path.Length == 1)
                        MouseInjector.Click(path[0].X, path[0].Y, "Click", token, Valid);
                    else
                    {
                        MouseInjector.Stroke(path, token, Valid);
                        drags++;
                    }
                    done++;
                }
            }
            await Task.Delay(180, token);
            Check();
            var after = Sample(samples);
            var changed = before.Zip(after).Count(pair => pair.First != pair.Second);
            if (changed == 0) throw new InvalidOperationException("轨迹采样点未见变化，请看屏核验画布。");
            return FileToolJson.Ok($"已在画布执行 {drags} 次按住鼠标拖动、{done-drags} 次点按。请用 see_screen 查看实际效果。",
                new { windowId = target.Handle.ToInt64(), count = done, drags, dots = done-drags, changed, colors = groups.Select(g => g.Color).Distinct().ToArray(),
                    canvas = new { bounds.X, bounds.Y, bounds.Width, bounds.Height } });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) when (ex is InvalidOperationException or KeyNotFoundException or FormatException or ElementNotAvailableException or System.Runtime.InteropServices.COMException)
        {
            return new(ToolOutcome.Failed, $"已完成 {done} 笔。{ex.Message} 已落笔部分请勿重放。", Error: "stroke_failed");
        }
    }
}
