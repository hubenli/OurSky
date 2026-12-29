using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OurSky.Automation.Execution;

namespace OurSky.Agent;

/// <summary>图形内容完全由模型设计。只接受路径和颜色，不执行脚本或加载外部资源。</summary>
internal sealed class DrawingTool(MousePriority mouse) : IToolExecutor
{
    public void Register(ToolRegistry registry)
    {
        var schema = JsonSerializer.SerializeToElement(new
        {
            type = "object", additionalProperties = false, required = new[] { "layers" },
            properties = new
            {
                background = new { type = "string", description = "背景 #RRGGBB，默认白色" },
                layers = new
                {
                    type = "array", minItems = 1, maxItems = 150,
                    items = new
                    {
                        type = "object", additionalProperties = false, required = new[] { "path", "color" },
                        properties = new
                        {
                            path = new { type = "string", description = "SVG 路径数据，例如 M500 100 L150 800 L850 800 Z。可用 M L Q C A Z 和多段子路径" },
                            color = new { type = "string", description = "#RRGGBB" },
                            width = new { type = "number", description = "默认0表示填充，正数为描线宽度 1..100" }
                        }
                    }
                }
            }
        });
        registry.Register(new("draw_picture", "画一幅新图并用 Windows 画图打开，可继续编辑。画布 1000×1000，从后往前一次提交完整作品。建议 12 到 24 层，同色图形用 M 开始多个子路径合并，避免输出截断。自动生成唯一 PNG，不修改已有文档。", ToolRisk.StateChanging, schema,
            ProducesDrawing: true), this);
    }

    internal static Task<byte[]> RenderAsync(JsonElement args, CancellationToken token)
    {
        var result = new TaskCompletionSource<byte[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { result.SetResult(Render(args, token)); }
            catch (OperationCanceledException) { result.SetCanceled(token); }
            catch (Exception ex) { result.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return result.Task;
    }

    private static SolidColorBrush Brush(string? hex)
    {
        if (hex is not { Length: 7 } || hex[0] != '#' ||
            !uint.TryParse(hex.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb))
            throw new FormatException("颜色应为 #RRGGBB。");
        return new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    }

    private static byte[] Render(JsonElement args, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var layers = args.GetProperty("layers");
        if (layers.GetArrayLength() is < 1 or > 150) throw new FormatException("需要 1 到 150 个图层。");
        var visual = new DrawingVisual();
        var background = Brush(args.TryGetProperty("background", out var bg) ? bg.GetString() : "#FFFFFF");
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(background, null, new Rect(0, 0, 1000, 1000));
            foreach (var layer in layers.EnumerateArray())
            {
                token.ThrowIfCancellationRequested();
                var path = layer.GetProperty("path").GetString();
                if (path is not { Length: > 0 and <= 4096 }) throw new FormatException("路径为空或过长。");
                var geometry = Geometry.Parse(path);
                var bounds = geometry.Bounds;
                if (bounds.IsEmpty || !double.IsFinite(bounds.X + bounds.Y + bounds.Width + bounds.Height) ||
                    bounds.Left < -2000 || bounds.Top < -2000 || bounds.Right > 3000 || bounds.Bottom > 3000)
                    throw new FormatException("图层范围无效。");
                var color = Brush(layer.GetProperty("color").GetString());
                var width = layer.TryGetProperty("width", out var w) ? w.GetDouble() : 0;
                if (!double.IsFinite(width) || width is < 0 or > 100) throw new FormatException("线宽应为 0..100。");
                dc.DrawGeometry(width == 0 ? color : null, width == 0 ? null : new Pen(color, width), geometry);
            }
        }
        var image = new RenderTargetBitmap(1000, 1000, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        var pixels = new int[1000000];
        image.CopyPixels(pixels, 4000, 0);
        if (pixels.All(p => p == pixels[0])) throw new FormatException("画面是纯色，请检查路径和填充。");
        using var buffer = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(buffer);
        return buffer.ToArray();
    }

    public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        byte[] png;
        try { png = await RenderAsync(call.Arguments, token); }
        catch (Exception ex) when (ex is FormatException or KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            return new(ToolOutcome.Failed, "图层格式错误，请修正后重新提交。", Error: ex.Message);
        }
        token.ThrowIfCancellationRequested();
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OurSky", "Drawings");
        Directory.CreateDirectory(root);
        CleanupDrawings(root);
        var name = $"OurSky-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..8]}";
        var file = Path.Combine(root, name + ".png");
        await using (var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await stream.WriteAsync(png, token);
        var opened = false;
        try
        {
            await mouse.WaitAsync(token);
            var revision = mouse.Revision;
            var paint = InstalledApps.Resolve("画图", token);
            if (paint != null && InstalledApps.IsValid("画图", paint))
            {
                var info = new ProcessStartInfo(paint) { UseShellExecute = true, Verb = "open" };
                info.ArgumentList.Add(file);
                token.ThrowIfCancellationRequested();
                using var process = Process.Start(info);
                for (int i = 0; i < 30 && !opened; i++)
                {
                    await Task.Delay(150, token);
                    var target = DesktopController.FindWindow("画图", titleFragment: name);
                    if (target == null) continue;
                    if (mouse.Revision != revision || mouse.Paused) break;
                    opened = DesktopController.ActivateWindow(target.Handle)
                        && WindowsGuiBackend.SceneWindow()?.Handle == target.Handle;
                }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { }
        return FileToolJson.Ok(opened ? "已生成非空 PNG 并核验画图窗口标题。" : "PNG 已生成，未能确认画图窗口。请告知文件路径，勿重复生成。",
            new { file, opened, bytes = png.Length, layers = call.Arguments.GetProperty("layers").GetArrayLength() });
    }

    /// <summary>保留最近 100 张或 14 天内的生成图，清理更早的旧图（只删本工具命名规则的文件）。</summary>
    internal static void CleanupDrawings(string root)
    {
        try
        {
            var files = new DirectoryInfo(root).GetFiles("OurSky-*.png")
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();
            var cutoff = DateTime.UtcNow.AddDays(-14);
            for (var i = 0; i < files.Count; i++)
                if (i >= 100 || files[i].LastWriteTimeUtc < cutoff)
                    try { files[i].Delete(); } catch { /* 被占用时跳过 */ }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException) { }
    }
}
