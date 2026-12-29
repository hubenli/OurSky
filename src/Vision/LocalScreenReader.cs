using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text.RegularExpressions;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using OurSky.Annotations;
using OurSky.Capture;
using OurSky.Sessions;

namespace OurSky.Vision;

/// <summary>只在提问时识别最新帧。OCR 返回文字与图像像素坐标，不产生执行指令。</summary>
internal sealed partial class LocalScreenReader(ISessionCoordinator sessions)
{
    public Task<VisionTurnOutcome> ReadAsync(string question, CaptureFrame frame, CancellationToken token)
    {
        var turn = sessions.BeginTurn();
        return Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            var engine = OcrEngine.TryCreateFromLanguage(new Language("zh-Hans"))
                ?? OcrEngine.TryCreateFromUserProfileLanguages()
                ?? OcrEngine.TryCreateFromLanguage(new Language("en-US"))
                ?? throw new InvalidOperationException("请在 Windows 语言选项中安装中文或英文的光学字符识别组件。");
            if (frame.PixelWidth > OcrEngine.MaxImageDimension || frame.PixelHeight > OcrEngine.MaxImageDimension)
                throw new InvalidOperationException("画面超过 Windows 文字识别的尺寸限制，请在详情中指定窗口。");
            if (!MemoryMarshal.TryGetArray(frame.BgraPixels, out var bytes) || bytes.Array is null ||
                bytes.Count != checked(frame.PixelWidth * frame.PixelHeight * 4))
                throw new InvalidOperationException("尚无有效画面，请稍后再问。");

            using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                bytes.Array.AsBuffer(bytes.Offset, bytes.Count), BitmapPixelFormat.Bgra8,
                frame.PixelWidth, frame.PixelHeight, BitmapAlphaMode.Ignore);
            var result = await engine.RecognizeAsync(bitmap).AsTask(token);
            token.ThrowIfCancellationRequested();
            var target = ExtractTarget(question);
            var marks = new List<AnnotationRect>();
            string answer;
            if (!string.IsNullOrEmpty(target))
            {
                foreach (var line in result.Lines)
                {
                    var words = line.Words;
                    var compact = string.Concat(words.Select(w => w.Text));
                    var index = compact.IndexOf(target, StringComparison.OrdinalIgnoreCase);
                    if (index < 0) continue;
                    var offset = 0;
                    var bounds = Windows.Foundation.Rect.Empty;
                    foreach (var word in words)
                    {
                        if (offset < index + target.Length && offset + word.Text.Length > index)
                            bounds.Union(word.BoundingRect);
                        offset += word.Text.Length;
                    }
                    if (bounds.IsEmpty) continue;
                    marks.Add(new($"ocr-{marks.Count}", target, bounds.X, bounds.Y,
                        bounds.Width, bounds.Height, AnnotationCoordinateUnit.ImagePixels));
                    if (marks.Count >= 8) break;
                }
                answer = marks.Count == 0 ? $"本地识屏未找到文字「{target}」。只能定位可见文字，无法识别纯图标。"
                    : $"本地识屏找到 {marks.Count} 处「{target}」。";
            }
            else
            {
                var lines = result.Lines.Select(l => l.Text.Trim()).Where(s => s.Length >= 2)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Take(24);
                var excerpt = string.Join(" · ", lines);
                answer = excerpt.Length == 0 ? "本地识屏没有读到清晰的文字。"
                    : "本地识屏读到的部分文字\n" + (excerpt.Length > 400 ? excerpt[..400] + "…" : excerpt);
            }

            return new VisionTurnOutcome(turn, answer, marks, null, frame, false, null,
                VisionAskOrchestrator.ClassifyIntent(question), false, 0);
        }, token);
    }

    [GeneratedRegex(@"(?:标出|框出|指出|定位|找到|找一下|找找|查找|搜索|标记|圈出)(?:屏幕上|画面中|桌面上)?(?:的)?(?<target>.+)$|^(?:请问)?(?<target>.+?)(?:在哪儿|在哪里|在哪)$")]
    private static partial Regex LocatePattern();

    internal static string? ExtractTarget(string question)
    {
        var text = string.Concat(question.Where(c => !char.IsWhiteSpace(c))).TrimEnd('。', '！', '!', '？', '?');
        if (text.Length > 150) return null;
        var target = LocatePattern().Match(text).Groups["target"].Value.Trim('：', ':', '“', '”', '「', '」', '"', '‘', '’');
        return target.Length is > 0 and <= 64 ? target : null;
    }
}
