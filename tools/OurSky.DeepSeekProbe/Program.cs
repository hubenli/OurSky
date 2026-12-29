using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OurSky.Configuration;
using OurSky.Sessions;
using OurSky.Vision;
using OurSky.Vision.DeepSeek;

namespace OurSky.DeepSeekProbe;

/// <summary>
/// 真实 DeepSeek 视觉链路探针。只有本程序显式运行且环境变量提供密钥时才发网。
/// 默认只生成内存中的合成测试页，不读取、不保存真实屏幕或密钥；stdout 仅输出脱敏结果。
/// </summary>
public static class Program
{
    private const string KeyName = "OURSKY_VISION_API_KEY";
    private const int Width = 720;
    private const int Height = 420;

    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        var scenario = ReadOption(args, "--scenario") ?? "smoke";
        if (scenario is not ("smoke" or "locate" or "rewrite"))
        {
            Console.Error.WriteLine("场景仅支持 smoke（默认）、locate、rewrite。");
            return 2;
        }

        if (args.Contains("--dry-run", StringComparer.Ordinal))
        {
            var png = RenderSyntheticFrame();
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                mode = "dry-run (no network)",
                scenario,
                imageBytes = png.Length,
                width = Width,
                height = Height,
                pngSignatureValid = png.Length > 8 && png[0] == 137 && png[1] == 80 && png[2] == 78 && png[3] == 71,
                sha256 = Convert.ToHexString(SHA256.HashData(png))
            }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }

        var apiKey = Environment.GetEnvironmentVariable(KeyName);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            Console.Error.WriteLine($"{KeyName} 未设置。请仅在当前进程或用户环境变量中提供，不要把密钥写进仓库。");
            return 2;
        }

        var model = Environment.GetEnvironmentVariable("OURSKY_VISION_MODEL") is { Length: > 0 } configuredModel
            ? configuredModel
            : "deepseek-flash";
        var baseUrl = Environment.GetEnvironmentVariable("OURSKY_VISION_BASE_URL") is { Length: > 0 } configuredBase
            ? configuredBase
            : "https://api.deepseek.com";
        var maxTokens = int.TryParse(Environment.GetEnvironmentVariable("OURSKY_VISION_MAX_TOKENS"), out var parsedTokens)
            ? parsedTokens
            : 1024;
        var timeoutSeconds = int.TryParse(Environment.GetEnvironmentVariable("OURSKY_VISION_TIMEOUT_SECONDS"), out var parsedTimeout)
            ? parsedTimeout
            : 60;
        var proxy = Environment.GetEnvironmentVariable("OURSKY_VISION_PROXY");

        var options = Options.Create(new CloudServicesOptions
        {
            Vision = new VisionServiceOptions
            {
                BaseUrl = baseUrl,
                ChatCompletionsPath = "/chat/completions",
                Model = model,
                MaxTokens = maxTokens,
                ThinkingEnabled = false,
                ApiKeySecretName = KeyName
            }
        });

        using var handler = new HttpClientHandler();
        if (!string.IsNullOrWhiteSpace(proxy))
        {
            handler.Proxy = new WebProxy(proxy);
            handler.UseProxy = true;
        }

        using var http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 5, 300))
        };
        var client = new DeepSeekVisionClient(
            http,
            options,
            new EnvironmentSecretStore(),
            NullLogger<DeepSeekVisionClient>.Instance);

        byte[]? image = null;
        string userText;
        switch (scenario)
        {
            case "locate":
                image = RenderSyntheticFrame();
                userText = "请只标出图中「运行」按钮的位置，用矩形框出，不要点击，不要给计划。只依据图片中实际可见的内容。";
                break;
            case "rewrite":
                userText = "请把这句话改写得更简洁：请帮我先检查当前设置，然后再开始。只输出改写后的句子，不要执行任何操作。";
                break;
            default:
                image = RenderSyntheticFrame();
                userText = "请读取图片中的页面标题和运行状态。只回答你实际看到的内容，不要执行任何操作。";
                break;
        }

        var request = new VisionRequest(
            SessionId.New(),
            TurnId.New(),
            new SourceId("synthetic:probe"),
            FrameId: 1,
            UserText: userText,
            PngOrJpegImageBytes: image is null ? null : image.AsMemory(),
            ImageMimeType: image is null ? null : "image/png");

        var started = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            var response = await client.AskAsync(request);
            started.Stop();
            var validation = VisionResponseValidator.Validate(response);
            var report = new
            {
                timestamp = DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture),
                scenario,
                endpointHost = new Uri(baseUrl).Host,
                configuredModel = model,
                thinkingEnabled = false,
                maxTokens,
                credential = "present (redacted)",
                imageSent = image is not null,
                imageBytes = image?.Length ?? 0,
                imageWidth = image is null ? (int?)null : Width,
                imageHeight = image is null ? (int?)null : Height,
                elapsedMs = started.ElapsedMilliseconds,
                responseModel = response.ResponseModel,
                responseId = response.ResponseId,
                finishReason = response.FinishReason,
                isComplete = response.IsComplete,
                locallyValid = validation.IsValid,
                validationReason = validation.Reason,
                answer = response.Answer,
                annotations = response.Annotations,
                planStepCount = response.Plan?.Steps.Count ?? 0,
                usage = response.Usage
            };

            Console.OutputEncoding = System.Text.Encoding.UTF8;
            Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));
            return validation.IsValid ? 0 : 3;
        }
        catch (VisionServiceException ex)
        {
            started.Stop();
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                error = "vision_service",
                category = ex.Category,
                status = ex.StatusCode,
                message = ex.Message,
                elapsedMs = started.ElapsedMilliseconds
            }, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return 1;
        }
        catch (VisionProtocolException ex)
        {
            started.Stop();
            Console.Error.WriteLine(JsonSerializer.Serialize(new
            {
                error = "vision_protocol",
                code = ex.Code,
                message = ex.Message,
                elapsedMs = started.ElapsedMilliseconds
            }, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            return 3;
        }
    }

    private static string? ReadOption(string[] args, string name)
        => FindOption(args, name, out var value) ? value : null;

    private static bool FindOption(string[] args, string name, out string? value)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == name)
            {
                value = i + 1 < args.Length ? args[i + 1] : null;
                return true;
            }
        }

        value = null;
        return false;
    }

    /// <summary>在内存中绘制固定的中文合成测试页并编码为 PNG；不落盘、不读取真实屏幕。</summary>
    private static byte[] RenderSyntheticFrame()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(245, 247, 250)), null, new Rect(0, 0, Width, Height));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(26, 92, 196)), null, new Rect(0, 0, Width, 82));
            DrawText(dc, "OurSky 视觉联调测试页", 34, 20, 32, Brushes.White, FontWeights.SemiBold);
            DrawText(dc, "合成测试画面 · 不含真实屏幕内容", 38, 104, 20, new SolidColorBrush(Color.FromRgb(71, 85, 105)), FontWeights.Normal);

            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromRgb(230, 247, 235)),
                new Pen(new SolidColorBrush(Color.FromRgb(34, 139, 76)), 2),
                new Rect(36, 150, 392, 110), 12, 12);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(22, 163, 74)), null, new Point(70, 205), 13, 13);
            DrawText(dc, "当前状态：运行中", 98, 181, 32, new SolidColorBrush(Color.FromRgb(20, 83, 45)), FontWeights.Bold);

            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromRgb(37, 99, 235)),
                new Pen(new SolidColorBrush(Color.FromRgb(29, 78, 216)), 2),
                new Rect(460, 170, 210, 68), 10, 10);
            DrawText(dc, "运行", 0, 0, 30, Brushes.White, FontWeights.Bold, centeredIn: new Rect(460, 170, 210, 68));

            dc.DrawRoundedRectangle(
                new SolidColorBrush(Colors.White),
                new Pen(new SolidColorBrush(Color.FromRgb(148, 163, 184)), 2),
                new Rect(36, 298, 300, 64), 10, 10);
            DrawText(dc, "复核意见：周五复核", 54, 314, 24, new SolidColorBrush(Color.FromRgb(30, 41, 59)), FontWeights.Normal);

            DrawText(dc, "本页仅用于验证真实视觉 API 的图片输入与结构化输出。", 38, 380, 16, new SolidColorBrush(Color.FromRgb(100, 116, 139)), FontWeights.Normal);
        }

        var bitmap = new RenderTargetBitmap(Width, Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return ms.ToArray();
    }

    private static void DrawText(
        DrawingContext dc,
        string text,
        double x,
        double y,
        double fontSize,
        Brush brush,
        FontWeight weight,
        Rect? centeredIn = null)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.GetCultureInfo("zh-CN"),
            FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Microsoft YaHei UI"), FontStyles.Normal, weight, FontStretches.Normal),
            fontSize,
            brush,
            1.0);
        var origin = centeredIn is { } area
            ? new Point(area.X + (area.Width - formatted.Width) / 2, area.Y + (area.Height - formatted.Height) / 2)
            : new Point(x, y);
        dc.DrawText(formatted, origin);
    }
}
