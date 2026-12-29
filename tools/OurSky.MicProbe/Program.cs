using System.IO;
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Text;
using System.Text.Json;
using OurSky.Speech;

namespace OurSky.MicProbe;

/// <summary>
/// 真实麦克风探针（S2-A / 语音链路实机验收）：
/// 真实枚举 WASAPI 采集设备 → 真实打开默认输入设备 → 采集若干秒 PCM → 统计电平与 VoiceSegmenter 断句结果
/// → 可选 --speak 时经真实扬声器播放中文 TTS（合成声，非真人），由真实麦克风采集后做本地识别（WindowsVoice.Recognize）。
/// 写 JSON 到工作区 tmp/（OURSKY_MIC_PROBE_OUT 可覆盖）。不保存音频到磁盘（只保留统计/识别文本），不调云端，不写仓库目录。
/// </summary>
internal static class Program
{
    [STAThread]
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var seconds = 3.0;
        var outDir = ResolveOutDir();
        var speakText = "";
        var ttsMatrix = false;
        string? captureDeviceId = null;
        string? renderDeviceId = null;
        string? recognizeFile = null;
        string? saveWavDir = null;
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] == "--seconds" && i + 1 < args.Length && double.TryParse(args[i + 1], out var s)) seconds = Math.Clamp(s, 1, 30);
            if (args[i] == "--out" && i + 1 < args.Length) outDir = args[i + 1];
            if (args[i] == "--speak" && i + 1 < args.Length) speakText = args[i + 1];
            if (args[i] == "--capture-id" && i + 1 < args.Length) captureDeviceId = args[i + 1];
            if (args[i] == "--render-id" && i + 1 < args.Length) renderDeviceId = args[i + 1];
            if (args[i] == "--recognize-file" && i + 1 < args.Length) recognizeFile = args[i + 1];
            if (args[i] == "--asr-matrix" && i + 1 < args.Length) recognizeFile = args[i + 1]; // 语法糖：同一文件
            if (args[i] == "--save-wav" && i + 1 < args.Length) saveWavDir = args[i + 1];
            if (args[i] == "--tts-matrix") ttsMatrix = true;
        }
        Directory.CreateDirectory(outDir);
        var report = new Dictionary<string, object?>
        {
            ["at"] = DateTimeOffset.Now.ToString("O"),
            ["os"] = Environment.OSVersion.VersionString,
            ["speak_text"] = string.IsNullOrWhiteSpace(speakText) ? null : speakText
        };
        if (ttsMatrix)
        {
            // 离线 TTS 回归矩阵：同一批 V-1 句子合成 → 产品本地识别路径；不保存 WAV、不调用麦克风/云端。
            string[] phrases = ["打开记事本", "打开微信", "打开浏览器", "最大化窗口", "帮我打开QQ", "停止", "等一下", "把字幕调大", "屏幕上有什么", "在记事本输入你好"];
            var rows = new List<object>();
            var correct = 0;
            foreach (var phrase in phrases)
            {
                var wav = WindowsVoice.Synthesize(phrase, default);
                var detail = WindowsVoice.RecognizeDetailed(wav, default);
                var expected = OurSky.Speech.TranscriptNormalizer.Normalize(phrase).Text;
                var got = detail.Text;
                if (got == expected) correct++;
                rows.Add(new
                {
                    phrase,
                    raw_text = detail.RawText,
                    raw_confidence = Math.Round(detail.RawConfidence, 4),
                    below_threshold = detail.BelowThreshold,
                    no_speech = detail.NoSpeech,
                    final_text = got,
                    expected,
                    correct = got == expected
                });
            }
            report["tts_matrix"] = rows;
            report["correct"] = correct;
            report["total"] = phrases.Length;
            var mpath = Path.Combine(outDir, "tts-matrix.json");
            await File.WriteAllTextAsync(mpath, JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));
            Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));
            Console.WriteLine("report=" + mpath);
            return 0;
        }
        if (!string.IsNullOrWhiteSpace(recognizeFile))
        {
            // 直接走产品识别路径（WindowsVoice.Recognize），并给出原始结果/置信度与格式信息。
            try
            {
                var wav = await File.ReadAllBytesAsync(recognizeFile);
                var (rate, channels, bits) = WavFormat(wav);
                report["recognize_file"] = recognizeFile;
                report["wav_format"] = new { rate, channels, bits, bytes = wav.Length };
                var text = OurSky.Speech.WindowsVoice.Recognize(wav, default);
                report["recognize_result"] = text;
                report["recognize_threshold"] = 0.16;
                var raw = RawRecognize(wav);
                report["raw_result"] = new { text = raw.Text, confidence = raw.Confidence };
                report["verdict"] = new
                {
                    recognized = text.Length > 0,
                    confidence_below_threshold = raw.Confidence < 0.16,
                    note = "WindowsVoice.Recognize 完整路径；普通文本阈值 0.16，规范化桌面命令下限 0.01（WindowsVoice.cs）。"
                };
            }
            catch (Exception ex)
            {
                report["error"] = ex.GetType().Name + ": " + ex.Message;
                report["hresult"] = $"0x{ex.HResult:X8}";
            }
            var path0 = Path.Combine(outDir, "recognize-probe.json");
            await File.WriteAllTextAsync(path0, JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));
            Console.WriteLine("report=" + path0);
            Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            }));
            return report.ContainsKey("error") ? 1 : 0;
        }
        try
        {
            var options = WindowsMicrophone.List();
            report["devices"] = options.Select(d => new { id = d.Id, name = d.Name }).ToArray();
            using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            var endpoint = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Capture, NAudio.CoreAudioApi.Role.Multimedia);
            report["default_friendly_name"] = endpoint.FriendlyName;
            report["default_state"] = endpoint.State.ToString();
            endpoint.Dispose();
            var defaultRender = enumerator.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
            report["default_render_friendly_name"] = defaultRender.FriendlyName;
            report["default_render_state"] = defaultRender.State.ToString();
            defaultRender.Dispose();
            report["render_devices"] = enumerator.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active)
                .Select(d => new { id = d.ID, name = d.FriendlyName }).ToArray();
            report["render_device_number"] = RenderDeviceNumber(renderDeviceId);

            var (ep, capture) = WindowsMicrophone.Open(captureDeviceId);
            try
            {
                var frames = new PcmFrames();
                var segmenter = new VoiceSegmenter();
                var totalBytes = 0;
                var frameCount = 0;
                var maxLevel = -90d;
                var segments = 0;
                var wavs = new List<byte[]>();
                var segmentWavBytes = 0;
                var speakingDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                capture.DataAvailable += (_, e) =>
                {
                    totalBytes += e.BytesRecorded;
                    frames.Push(e.Buffer.AsSpan(0, e.BytesRecorded), frame =>
                    {
                        frameCount++;
                        var wav = segmenter.Push(frame, false, out var onset);
                        maxLevel = Math.Max(maxLevel, segmenter.LevelDb);
                        if (wav is not null)
                        {
                            segments++;
                            segmentWavBytes += wav.Length;
                            if (wavs.Count < 8 && wav.Length > 0) wavs.Add(wav);
                        }
                    });
                };
                capture.StartRecording();
                if (!string.IsNullOrWhiteSpace(speakText))
                {
                    // 合成到 wav 再经指定输出设备播放（可避开默认输出到耳机导致麦克风收不到）。
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            var wav = OurSky.Speech.WindowsVoice.Synthesize(speakText, default);
                            using var ms = new MemoryStream(wav);
                            using var reader = new NAudio.Wave.WaveFileReader(ms);
                            using var player = new NAudio.Wave.WaveOutEvent
                            {
                                DesiredLatency = 100,
                                DeviceNumber = RenderDeviceNumber(renderDeviceId)
                            };
                            player.Init(reader);
                            player.Play();
                            while (player.PlaybackState == NAudio.Wave.PlaybackState.Playing) Thread.Sleep(50);
                        }
                        finally { speakingDone.TrySetResult(); }
                    });
                    await Task.Delay(TimeSpan.FromSeconds(seconds));
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(seconds));
                }
                capture.StopRecording();
                try { await speakingDone.Task.WaitAsync(TimeSpan.FromSeconds(5)); } catch { /* 不阻塞 */ }

                // V-1 真人复测：把每个语音片段落盘为 WAV，便于复核与 --recognize-file 复跑。
                var savedWavs = new List<string>();
                if (!string.IsNullOrWhiteSpace(saveWavDir))
                {
                    Directory.CreateDirectory(saveWavDir);
                    for (var i = 0; i < wavs.Count; i++)
                    {
                        var file = Path.Combine(saveWavDir, $"segment-{i + 1}.wav");
                        await File.WriteAllBytesAsync(file, wavs[i]);
                        savedWavs.Add(file);
                    }
                }

                var recognized = new List<string>();
                var recognitionDetails = new List<object>();
                var recognizerAvailable = false;
                try
                {
                    var recognizers = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers()
                        .Select(r => r.Culture.Name).ToArray();
                    report["local_recognizers"] = recognizers;
                    recognizerAvailable = recognizers.Contains("zh-CN");
                }
                catch (Exception ex) { report["recognizer_error"] = ex.GetType().Name + ": " + ex.Message; }

                foreach (var wav in wavs)
                {
                    try
                    {
                        var detail = WindowsVoice.RecognizeDetailed(wav, default);
                        if (!string.IsNullOrWhiteSpace(detail.Text)) recognized.Add(detail.Text);
                        recognitionDetails.Add(new
                        {
                            text = detail.Text,
                            raw_text = detail.RawText,
                            raw_confidence = Math.Round(detail.RawConfidence, 3),
                            below_threshold = detail.BelowThreshold,
                            no_speech = detail.NoSpeech
                        });
                    }
                    catch (Exception ex) { report["recognize_error"] = ex.GetType().Name + ": " + ex.Message; }
                }
                var received = totalBytes > 0;
                report["saved_wavs"] = savedWavs.ToArray();
                report["capture"] = new
                {
                    started = true,
                    seconds,
                    bytes = totalBytes,
                    frames = frameCount,
                    max_level_db = Math.Round(maxLevel, 1),
                    segments,
                    segment_bytes = segmentWavBytes,
                    received_audio = received
                };
                report["recognition"] = new
                {
                    source = string.IsNullOrWhiteSpace(speakText) ? "silence/no-speech" : "synthesized-tts-zh-CN (非真人声)",
                    recognizer_available = recognizerAvailable,
                    wav_segments = wavs.Count,
                    recognized = recognized.ToArray(),
                    details = recognitionDetails.ToArray(),
                    matched = !string.IsNullOrWhiteSpace(speakText) && recognized.Any(t => t.Contains(speakText, StringComparison.Ordinal)),
                    expected = string.IsNullOrWhiteSpace(speakText) ? null : speakText
                };
                report["verdict"] = new
                {
                    received_real_audio = received,
                    frames_produced = frameCount > 0,
                    recognized_any = recognized.Count > 0,
                    matched_expected = !string.IsNullOrWhiteSpace(speakText) && recognized.Any(t => t.Contains(speakText, StringComparison.Ordinal)),
                    note = string.IsNullOrWhiteSpace(speakText)
                        ? "真实设备采集 + 本地识别；未带 --speak：声源为真人声（复测者朗读 docs/24 的句子）"
                        : "真实设备采集 + 本地识别；声源为合成 TTS（不是真人声）"
                };
            }
            finally
            {
                try { capture.StopRecording(); } catch { }
                capture.Dispose();
                ep.Dispose();
            }
        }
        catch (Exception ex)
        {
            report["error"] = ex.GetType().Name + ": " + ex.Message;
            report["hresult"] = $"0x{ex.HResult:X8}";
        }
        var path = Path.Combine(outDir, "mic-probe.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        Console.WriteLine("report=" + path);
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
        return report.ContainsKey("error") ? 1 : 0;
    }

    private static string ResolveOutDir()
    {
        var configured = Environment.GetEnvironmentVariable("OURSKY_MIC_PROBE_OUT");
        if (!string.IsNullOrWhiteSpace(configured)) return configured;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? gitRoot = null;
        while (dir is not null)
        {
            var parent = dir.FullName;
            if (Directory.Exists(Path.Combine(parent, "tmp"))) return Path.Combine(parent, "tmp", "mic-probe");
            if (gitRoot is null && Directory.Exists(Path.Combine(parent, ".git"))) gitRoot = parent;
            dir = dir.Parent;
        }
        return Path.Combine(gitRoot ?? Directory.GetCurrentDirectory(), "tmp", "mic-probe");
    }

    /// <summary>把渲染端点 ID 映射成 NAudio 的 WaveOut 设备号（按 FriendlyName 匹配）。</summary>
    private static int RenderDeviceNumber(string? renderDeviceId)
    {
        if (string.IsNullOrWhiteSpace(renderDeviceId)) return -1; // WAVE_MAPPER（默认输出设备）
        using var enumerator = new NAudio.CoreAudioApi.MMDeviceEnumerator();
        var target = enumerator.EnumerateAudioEndPoints(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active)
            .FirstOrDefault(d => string.Equals(d.ID, renderDeviceId, StringComparison.OrdinalIgnoreCase));
        var name = target?.FriendlyName;
        if (name is null) return -1; // WAVE_MAPPER
        // WinMM waveOutGetDevCaps 拿产品名匹配设备号（NAudio 未暴露 WaveOut.DeviceCount 到本项目引用）。
        var count = waveOutGetNumDevs();
        for (uint i = 0; i < count; i++)
        {
            if (waveOutGetDevCaps(i, out var caps, (uint)Marshal.SizeOf<WaveOutCaps>()) != 0) continue;
            var product = caps.szPname ?? "";
            if (name.Contains(product, StringComparison.OrdinalIgnoreCase) || product.Contains(name, StringComparison.OrdinalIgnoreCase))
                return (int)i;
        }
        return -1;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WaveOutCaps
    {
        public ushort wMid, wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats;
        public ushort wChannels, wReserved1, dwSupport;
    }

    [DllImport("winmm.dll")] private static extern uint waveOutGetNumDevs();
    [DllImport("winmm.dll", CharSet = CharSet.Unicode)] private static extern uint waveOutGetDevCaps(nuint uDeviceID, out WaveOutCaps pwoc, uint cbwoc);

    /// <summary>读 WAV 头（16 字节起）：采样率、声道、位深。</summary>
    private static (int Rate, int Channels, int Bits) WavFormat(byte[] wav)
    {
        if (wav.Length < 44) return (0, 0, 0);
        var channels = BitConverter.ToInt16(wav, 22);
        var rate = BitConverter.ToInt32(wav, 24);
        var bits = BitConverter.ToInt16(wav, 34);
        return (rate, channels, bits);
    }

    /// <summary>不做阈值过滤的原始识别结果（对照用）。</summary>
    private static (string Text, float Confidence) RawRecognize(byte[] wav)
    {
        var recognizers = System.Speech.Recognition.SpeechRecognitionEngine.InstalledRecognizers();
        var info = recognizers.FirstOrDefault(r => r.Culture.Name == "zh-CN") ?? recognizers.FirstOrDefault();
        if (info is null) return ("", 0f);
        using var engine = new System.Speech.Recognition.SpeechRecognitionEngine(info);
        engine.LoadGrammar(new System.Speech.Recognition.DictationGrammar());
        using var stream = new MemoryStream(wav);
        engine.SetInputToWaveStream(stream);
        var result = engine.Recognize();
        return result is null ? ("", 0f) : (result.Text ?? "", result.Confidence);
    }
}
