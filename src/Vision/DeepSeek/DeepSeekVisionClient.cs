using System.Net.Http;
namespace OurSky.Vision.DeepSeek;

using System.Net.Http.Headers;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OurSky.Configuration;
using OurSky.Sessions;
using OurSky.Vision;

/// <summary>
/// DeepSeek 官方 Chat Completions 的真实图文适配器。
/// 主窗仅在用户启用云端后调用。请求最多内联一张图，默认 JSON Output + 非思考模式。
/// 返回内容仍只是候选答复/标注/计划，没有任何本地执行权限，密钥与原始内容不写日志。
/// </summary>
public sealed class DeepSeekVisionClient : IVisionClient
{
    private readonly HttpClient _http;
    private readonly IOptions<CloudServicesOptions> _options;
    private readonly ISecretStore _secrets;
    private readonly ILogger<DeepSeekVisionClient> _logger;

    public DeepSeekVisionClient(
        HttpClient http,
        IOptions<CloudServicesOptions> options,
        ISecretStore secrets,
        ILogger<DeepSeekVisionClient> logger)
    {
        _http = http;
        _options = options;
        _secrets = secrets;
        _logger = logger;
    }

    public async Task<VisionResponse> AskAsync(VisionRequest request, CancellationToken cancellationToken = default)
    {
        var vision = _options.Value.Vision;
        var apiKey = _secrets.GetSecret(vision.ApiKeySecretName);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogWarning("Vision API key secret {Name} is not configured", vision.ApiKeySecretName);
            return new VisionResponse(
                request.TurnId,
                new VisionAnswer($"视觉服务密钥未配置，请设置环境变量 {vision.ApiKeySecretName} 后重试。", NeedsClarification: true),
                Annotations: null,
                Plan: null,
                IsComplete: true);
        }

        var body = await CompleteAsync(request.UserText, request.PngOrJpegImageBytes, request.ImageMimeType, null, cancellationToken)
            .ConfigureAwait(false);
        return ParseVision(body, request);
    }

    internal async Task<string> CompleteAsync(string text, ReadOnlyMemory<byte>? image, string? mime, string? prompt,
        CancellationToken cancellationToken)
    {
        var vision = _options.Value.Vision;
        var apiKey = _secrets.GetSecret(vision.ApiKeySecretName);
        if (string.IsNullOrWhiteSpace(apiKey)) throw new InvalidOperationException("请先在设置中启用 DeepSeek。");
        var url = CombineUrl(vision.BaseUrl, vision.ChatCompletionsPath);
        if (!Uri.TryCreate(url, UriKind.Absolute, out var endpoint)
            || endpoint.Scheme is not ("http" or "https"))
        {
            throw new VisionServiceException("configuration", null, "视觉服务地址配置无效，需要绝对 http/https 地址。");
        }

        var payloadJson = DeepSeekVisionProtocol.BuildPayload(
            vision.Model,
            text,
            image,
            mime,
            vision.MaxTokens,
            vision.ThinkingEnabled, prompt);

        using var message = new HttpRequestMessage(HttpMethod.Post, endpoint);
        message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        message.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        message.Content = new StringContent(payloadJson, Encoding.UTF8, "application/json");

        var hasImage = image is { Length: > 0 };
        _logger.LogInformation(
            "DeepSeek vision request model={Model} image={HasImage} imageBytes={ImageBytes} jsonMode=true thinking={Thinking}",
            vision.Model,
            hasImage,
            hasImage ? image!.Value.Length : 0,
            vision.ThinkingEnabled);

        HttpResponseMessage response;
        string body;
        try
        {
            response = await _http.SendAsync(message, cancellationToken).ConfigureAwait(false);
            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    var status = (int)response.StatusCode;
                    var failure = MapHttpError(response.StatusCode);
                    _logger.LogWarning(
                        "DeepSeek vision HTTP failure status={Status} category={Category}",
                        status,
                        failure.Category);
                    throw failure;
                }

                body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("DeepSeek vision request timed out after {Seconds}s", _http.Timeout.TotalSeconds);
            throw new VisionServiceException(
                "timeout",
                null,
                $"视觉服务请求超时（{_http.Timeout.TotalSeconds:0} 秒）。");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning("DeepSeek vision network failure ({ExceptionType})", ex.GetType().Name);
            throw new VisionServiceException("network", null, "无法连接视觉服务，请检查网络或代理设置。", ex);
        }

        return body;
    }

    private VisionResponse ParseVision(string body, VisionRequest request)
    {
        VisionResponse parsed;
        try
        {
            parsed = DeepSeekVisionProtocol.ParseCompletion(body, request);
        }
        catch (VisionProtocolException ex)
        {
            // 只记录本地错误分类，不记录原始模型输出或密钥。
            _logger.LogWarning("DeepSeek vision response failed local protocol validation code={Code}", ex.Code);
            throw;
        }

        _logger.LogInformation(
            "DeepSeek vision response finish={FinishReason} model={ResponseModel} promptTokens={PromptTokens} completionTokens={CompletionTokens} totalTokens={TotalTokens} annotations={AnnotationCount} planSteps={PlanSteps}",
            parsed.FinishReason ?? "(none)",
            parsed.ResponseModel ?? "(none)",
            parsed.Usage?.PromptTokens ?? 0,
            parsed.Usage?.CompletionTokens ?? 0,
            parsed.Usage?.TotalTokens ?? 0,
            parsed.Annotations?.Count ?? 0,
            parsed.Plan?.Steps.Count ?? 0);

        return parsed;
    }

    private static VisionServiceException MapHttpError(System.Net.HttpStatusCode statusCode)
    {
        var status = (int)statusCode;
        return status switch
        {
            400 => new VisionServiceException("bad_request", status, "视觉服务拒绝了请求（HTTP 400），请检查模型名称、请求参数或图片格式。"),
            401 => new VisionServiceException("authentication", status, "视觉服务认证失败（HTTP 401），请检查 DeepSeek API Key 是否正确且有效。"),
            402 => new VisionServiceException("insufficient_balance", status, "DeepSeek 账户余额不足（HTTP 402），请充值或更换可用密钥后重试。"),
            403 => new VisionServiceException("permission_denied", status, "DeepSeek 拒绝访问该接口或模型（HTTP 403）。"),
            404 => new VisionServiceException("not_found", status, "DeepSeek 接口路径或模型不存在（HTTP 404），请检查 BaseUrl、路径和模型名称。"),
            429 => new VisionServiceException("rate_limited", status, "DeepSeek 请求被限流（HTTP 429），请稍后重试。"),
            >= 500 => new VisionServiceException("server_error", status, $"DeepSeek 服务端暂时不可用（HTTP {status}），未自动重试。"),
            _ => new VisionServiceException("http_error", status, $"视觉服务返回 HTTP {status}。")
        };
    }

    private static string CombineUrl(string baseUrl, string path)
    {
        return $"{baseUrl.TrimEnd('/')}/{path.TrimStart('/')}";
    }
}
