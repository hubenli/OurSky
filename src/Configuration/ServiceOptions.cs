namespace OurSky.Configuration;

/// <summary>三类云服务配置（图文 / ASR / TTS）相互独立。</summary>
public sealed class CloudServicesOptions
{
    public const string SectionName = "CloudServices";

    public VisionServiceOptions Vision { get; set; } = new();
    public SpeechRecognitionOptions SpeechRecognition { get; set; } = new();
    public SpeechSynthesisOptions SpeechSynthesis { get; set; } = new();
}

public sealed class VisionServiceOptions
{
    /// <summary>例如 https://api.deepseek.com</summary>
    public string BaseUrl { get; set; } = "https://api.deepseek.com";

    /// <summary>相对路径，例如 /chat/completions</summary>
    public string ChatCompletionsPath { get; set; } = "/chat/completions";

    public string Model { get; set; } = "deepseek-flash";

    /// <summary>单次模型输出上限，避免结构化 JSON 被截断，同时控制单次费用。</summary>
    public int MaxTokens { get; set; } = 2048;

    /// <summary>默认关闭思考模式，降低首次看屏延迟和输出费用；需要更强推理时可显式开启。</summary>
    public bool ThinkingEnabled { get; set; }

    /// <summary>密钥引用名，不把明文写入诊断日志。</summary>
    public string ApiKeySecretName { get; set; } = "OURSKY_VISION_API_KEY";

    /// <summary>
    /// 端点是否支持原生 OpenAI tools/tool_calls。null=未声明（沿用旧探测，会多一次请求）；
    /// true=直接原生；false=直接严格 JSON 信封。推荐在 appsettings 中显式声明。
    /// </summary>
    public bool? NativeToolsSupported { get; set; }
}

public enum SpeechProtocolKind
{
    DeepSeekNative = 0,
    OpenAiCompatible = 1
}

public sealed class SpeechRecognitionOptions
{
    public SpeechProtocolKind Protocol { get; set; } = SpeechProtocolKind.DeepSeekNative;
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string Path { get; set; } = "/v1/tools/asr";
    /// <summary>兼容模式下使用；原生 DeepSeek ASR 不发送模型名。</summary>
    public string? Model { get; set; }
    /// <summary>兼容模式下发送的识别语言（如 zh）；null/空表示不发送。</summary>
    public string? Language { get; set; } = "zh";
    /// <summary>兼容模式下的热词提示（偏置识别到桌面命令词）；null 使用内置命令词表，空串表示不发送。</summary>
    public string? Prompt { get; set; }
    /// <summary>兼容模式下的采样温度（默认 0，利于稳定转写）；null 表示不发送。</summary>
    public double? Temperature { get; set; } = 0;
    public string ApiKeySecretName { get; set; } = "OURSKY_ASR_API_KEY";
}

public sealed class SpeechSynthesisOptions
{
    public SpeechProtocolKind Protocol { get; set; } = SpeechProtocolKind.DeepSeekNative;
    public string BaseUrl { get; set; } = "https://api.deepseek.com";
    public string Path { get; set; } = "/v1/tools/tts";
    public string? Model { get; set; }
    public string? VoiceId { get; set; }
    public string ApiKeySecretName { get; set; } = "OURSKY_TTS_API_KEY";
}
