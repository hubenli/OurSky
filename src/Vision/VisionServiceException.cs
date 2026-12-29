namespace OurSky.Vision;

/// <summary>视觉服务传输或 HTTP 层失败。消息不包含密钥、请求正文或服务端原始响应。</summary>
public sealed class VisionServiceException : Exception
{
    public VisionServiceException(string category, int? statusCode, string message, Exception? inner = null)
        : base(message, inner)
    {
        Category = category;
        StatusCode = statusCode;
    }

    /// <summary>authentication / insufficient_balance / rate_limited / timeout / network / server / http。</summary>
    public string Category { get; }
    public int? StatusCode { get; }
}

/// <summary>显式开关下已发出请求，但响应内容不符合本地协议。消息不包含原始模型输出。</summary>
public sealed class VisionProtocolException : Exception
{
    public VisionProtocolException(string code, string message, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
    }

    public string Code { get; }
}
