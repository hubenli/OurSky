// P2-B2 过渡：旧 v1 执行链已标 [Obsolete]，本版本保留（一个版本后随旧链删除代码与测试）。届时移除本抑制。
#pragma warning disable CS0618
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OurSky.Annotations;
using OurSky.Automation.Authorization;
using OurSky.Configuration;
using OurSky.Sessions;
using OurSky.Vision;
using OurSky.Vision.DeepSeek;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>DeepSeek 真实适配器的离线协议测试。所有 HTTP 均由本进程假处理器响应，不发网、不使用真实密钥。</summary>
public class DeepSeekVisionClientTests
{
    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> _responder;

        public FakeHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder)
        {
            _responder = responder;
        }

        public int Calls { get; private set; }
        public Uri? RequestUri { get; private set; }
        public AuthenticationHeaderValue? Authorization { get; private set; }
        public string? RequestBody { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            RequestUri = request.RequestUri;
            Authorization = request.Headers.Authorization;
            RequestBody = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return await _responder(request, cancellationToken);
        }
    }

    private sealed class FakeSecrets : ISecretStore
    {
        private readonly string? _value;
        public FakeSecrets(string? value) => _value = value;
        public string? GetSecret(string secretName) => _value;
    }

    private static (DeepSeekVisionClient Client, FakeHandler Handler, HttpClient Http) Create(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder,
        string? apiKey = "unit-test-not-a-real-key",
        bool thinkingEnabled = false,
        int maxTokens = 2048,
        TimeSpan? timeout = null)
    {
        var handler = new FakeHandler(responder);
        var http = new HttpClient(handler) { Timeout = timeout ?? TimeSpan.FromSeconds(10) };
        var options = Options.Create(new CloudServicesOptions
        {
            Vision = new VisionServiceOptions
            {
                BaseUrl = "https://api.deepseek.com",
                ChatCompletionsPath = "/chat/completions",
                Model = "deepseek-flash",
                MaxTokens = maxTokens,
                ThinkingEnabled = thinkingEnabled,
                ApiKeySecretName = "OURSKY_VISION_API_KEY"
            }
        });
        var client = new DeepSeekVisionClient(
            http,
            options,
            new FakeSecrets(apiKey),
            NullLogger<DeepSeekVisionClient>.Instance);
        return (client, handler, http);
    }

    private static HttpResponseMessage JsonResponse(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static string Envelope(
        string content,
        string finishReason = "stop",
        int promptTokens = 12,
        int completionTokens = 5,
        int totalTokens = 17)
        => JsonSerializer.Serialize(new
        {
            id = "chatcmpl-unit-test",
            @object = "chat.completion",
            created = 1790000000,
            model = "deepseek-flash",
            choices = new[]
            {
                new
                {
                    index = 0,
                    finish_reason = finishReason,
                    message = new { role = "assistant", content }
                }
            },
            usage = new
            {
                prompt_tokens = promptTokens,
                completion_tokens = completionTokens,
                total_tokens = totalTokens,
                prompt_cache_hit_tokens = 2,
                prompt_cache_miss_tokens = promptTokens - 2,
                completion_tokens_details = new { reasoning_tokens = 0 }
            }
        });

    private static VisionRequest Request(string text, byte[]? image = null, string? mime = null)
        => new(
            SessionId.New(),
            TurnId.New(),
            new SourceId("test:unit"),
            42,
            text,
            image is null ? null : image.AsMemory(),
            mime);

    [Fact]
    public async Task TextOnlyRewrite_SendsJsonModeWithoutImage_AndParsesAnswerAndUsage()
    {
        var content = """{"answer":{"visibleText":"已润色：请点击运行按钮。","needsClarification":false},"annotations":[],"plan":null}""";
        var (client, handler, http) = Create((_, _) => Task.FromResult(JsonResponse(Envelope(content))));
        using var _ = http;

        var request = Request("请改写这句话，让语气更简洁", image: null);
        var response = await client.AskAsync(request);

        Assert.Equal(1, handler.Calls);
        Assert.Equal("https://api.deepseek.com/chat/completions", handler.RequestUri!.ToString());
        Assert.Equal("Bearer", handler.Authorization!.Scheme);
        Assert.Equal("unit-test-not-a-real-key", handler.Authorization.Parameter);
        Assert.DoesNotContain("data:image", handler.RequestBody!);
        Assert.DoesNotContain("image_url", handler.RequestBody!);

        using var doc = JsonDocument.Parse(handler.RequestBody!);
        var root = doc.RootElement;
        Assert.Equal("deepseek-flash", root.GetProperty("model").GetString());
        Assert.Equal("json_object", root.GetProperty("response_format").GetProperty("type").GetString());
        Assert.Equal("disabled", root.GetProperty("thinking").GetProperty("type").GetString());
        Assert.Equal(2048, root.GetProperty("max_tokens").GetInt32());
        Assert.False(root.GetProperty("stream").GetBoolean());
        var messages = root.GetProperty("messages");
        Assert.Equal(2, messages.GetArrayLength());
        Assert.Equal("system", messages[0].GetProperty("role").GetString());
        Assert.Contains("json", messages[0].GetProperty("content").GetString()!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("user", messages[1].GetProperty("role").GetString());
        Assert.Equal(JsonValueKind.String, messages[1].GetProperty("content").ValueKind);
        Assert.Equal(request.UserText, messages[1].GetProperty("content").GetString());

        Assert.NotNull(response.Answer);
        Assert.Equal("已润色：请点击运行按钮。", response.Answer!.VisibleText);
        Assert.False(response.Answer.NeedsClarification);
        Assert.Null(response.Annotations);
        Assert.Null(response.Plan);
        Assert.True(response.IsComplete);
        Assert.Equal("stop", response.FinishReason);
        Assert.Equal("deepseek-flash", response.ResponseModel);
        Assert.Equal("chatcmpl-unit-test", response.ResponseId);
        Assert.Equal(new VisionUsage(12, 5, 17, 2, 10, 0), response.Usage);
    }

    [Fact]
    public async Task ImageRequest_EmbedsExactlyOnePngDataUrl_AndParsesImagePixelAnnotations()
    {
        var png = FrameImageTicket.CreatePlaceholderPng(42, 800, 600).ToArray();
        var content = """{"answer":{"visibleText":"运行按钮在页面右侧。","needsClarification":false},"annotations":[{"targetDescription":"运行按钮","label":"运行","x":320,"y":180,"width":110,"height":44}],"plan":null}""";
        var (client, handler, http) = Create((_, _) => Task.FromResult(JsonResponse(Envelope(content))));
        using var _ = http;

        var request = Request("请标出运行按钮", png, "image/png");
        var response = await client.AskAsync(request);

        using var doc = JsonDocument.Parse(handler.RequestBody!);
        var userContent = doc.RootElement.GetProperty("messages")[1].GetProperty("content");
        Assert.Equal(JsonValueKind.Array, userContent.ValueKind);
        Assert.Equal(2, userContent.GetArrayLength());
        Assert.Equal("text", userContent[0].GetProperty("type").GetString());
        Assert.Equal(request.UserText, userContent[0].GetProperty("text").GetString());
        Assert.Equal("image_url", userContent[1].GetProperty("type").GetString());
        var dataUrl = userContent[1].GetProperty("image_url").GetProperty("url").GetString()!;
        const string prefix = "data:image/png;base64,";
        Assert.StartsWith(prefix, dataUrl, StringComparison.Ordinal);
        Assert.Equal(png, Convert.FromBase64String(dataUrl[prefix.Length..]));
        Assert.Single(
            doc.RootElement.GetProperty("messages").EnumerateArray(),
            m => m.GetProperty("content").ValueKind == JsonValueKind.Array);

        Assert.True(response.IsComplete);
        Assert.NotNull(response.Annotations);
        var rect = Assert.Single(response.Annotations!);
        Assert.Equal("运行按钮", rect.TargetDescription);
        Assert.Equal("运行", rect.Label);
        Assert.Equal(320, rect.X);
        Assert.Equal(180, rect.Y);
        Assert.Equal(110, rect.Width);
        Assert.Equal(44, rect.Height);
        Assert.Equal(AnnotationCoordinateUnit.ImagePixels, rect.Unit);
        Assert.Null(response.Plan);
    }

    [Fact]
    public async Task PlanJson_ParsesSteps_WithLocalTaskAndSessionIds_AndThinkingCanBeEnabled()
    {
        var content = """
            {"answer":{"visibleText":"已生成候选步骤，仅用于预览，尚未执行。","needsClarification":false},"annotations":[],"plan":{"goal":"填写复核意见并发送","targetApplication":"演示表单","steps":[{"stepIndex":1,"kind":"TypeText","sensitivity":"Ordinary","targetDescription":"复核输入框","inputPayload":"周五复核","expectedResult":"输入框显示周五复核"},{"stepIndex":2,"kind":"Click","sensitivity":"Sensitive","targetDescription":"发送按钮","inputPayload":null,"expectedResult":"消息发送一次"}]}}
            """;
        var (client, handler, http) = Create(
            (_, _) => Task.FromResult(JsonResponse(Envelope(content))),
            thinkingEnabled: true,
            maxTokens: 4096);
        using var _ = http;

        var request = Request("请给出填好并复核发送的步骤", new byte[] { 1, 2, 3, 4, 5 }, "image/png");
        var response = await client.AskAsync(request);

        using (var doc = JsonDocument.Parse(handler.RequestBody!))
        {
            Assert.Equal("enabled", doc.RootElement.GetProperty("thinking").GetProperty("type").GetString());
            Assert.Equal(4096, doc.RootElement.GetProperty("max_tokens").GetInt32());
        }

        Assert.True(response.IsComplete);
        var plan = Assert.IsType<ActionPlan>(response.Plan);
        Assert.Equal(request.SessionId, plan.SessionId);
        Assert.NotEqual(Guid.Empty, plan.TaskId.Value);
        Assert.Equal("填写复核意见并发送", plan.Goal);
        Assert.Equal("演示表单", plan.TargetApplication);
        Assert.Equal(1, plan.PlanVersion);
        Assert.Equal(2, plan.Steps.Count);
        var first = plan.Steps[0];
        Assert.Equal(1, first.StepIndex);
        Assert.Equal(ActionKind.TypeText, first.Kind);
        Assert.Equal(ActionSensitivity.Ordinary, first.Sensitivity);
        Assert.Equal("周五复核", first.InputPayload);
        var second = plan.Steps[1];
        Assert.Equal(2, second.StepIndex);
        Assert.Equal(ActionKind.Click, second.Kind);
        Assert.Equal(ActionSensitivity.Sensitive, second.Sensitivity);
        Assert.Null(second.InputPayload);
        Assert.True(VisionResponseValidator.Validate(response).IsValid);
    }

    [Fact]
    public async Task MissingSensitivityOrUnknownAction_IsNeverSilentlyTreatedAsOrdinary()
    {
        var missingSensitivity = """{"answer":{"visibleText":"预览","needsClarification":false},"annotations":[],"plan":{"goal":"发送","targetApplication":"演示","steps":[{"stepIndex":1,"kind":"Click","targetDescription":"发送","expectedResult":"已发送"}]}}""";
        var (client, _, http) = Create((_, _) => Task.FromResult(JsonResponse(Envelope(missingSensitivity))));
        using (http)
        {
            var ex = await Assert.ThrowsAsync<VisionProtocolException>(() => client.AskAsync(Request("请计划发送")));
            Assert.Equal("invalid_sensitivity", ex.Code);
        }

        var unknownAction = """{"answer":{"visibleText":"预览","needsClarification":false},"annotations":[],"plan":{"goal":"运行命令","targetApplication":"演示","steps":[{"stepIndex":1,"kind":"ExecuteShell","sensitivity":"Ordinary","targetDescription":"终端","expectedResult":"命令已执行"}]}}""";
        var (client2, _, http2) = Create((_, _) => Task.FromResult(JsonResponse(Envelope(unknownAction))));
        using (http2)
        {
            var response = await client2.AskAsync(Request("请自行决定如何操作"));
            Assert.NotNull(response.Plan);
            Assert.Equal(ActionKind.Unknown, response.Plan!.Steps[0].Kind);
            var validation = VisionResponseValidator.Validate(response);
            Assert.False(validation.IsValid);
            Assert.Equal("plan_unknown_action", validation.Reason);
        }
    }

    [Fact]
    public async Task TruncatedOrBlankContent_IsRejectedBySharedValidator()
    {
        var validJsonButLengthLimited = """{"answer":{"visibleText":"截断的答复","needsClarification":false},"annotations":[],"plan":null}""";
        var (client, _, http) = Create((_, _) => Task.FromResult(JsonResponse(Envelope(validJsonButLengthLimited, finishReason: "length"))));
        using (http)
        {
            var response = await client.AskAsync(Request("当前状态是什么"));
            Assert.False(response.IsComplete);
            Assert.Equal("length", response.FinishReason);
            var validation = VisionResponseValidator.Validate(response);
            Assert.False(validation.IsValid);
            Assert.Equal("response_incomplete", validation.Reason);
        }

        var (clientBlank, _, httpBlank) = Create((_, _) => Task.FromResult(JsonResponse(Envelope("   "))));
        using (httpBlank)
        {
            var response = await clientBlank.AskAsync(Request("当前状态是什么"));
            Assert.Null(response.Answer);
            Assert.True(response.IsComplete);
            var validation = VisionResponseValidator.Validate(response);
            Assert.False(validation.IsValid);
            Assert.Equal("empty_json_or_blank_response", validation.Reason);
        }
    }

    [Fact]
    public async Task MalformedModelContent_ThrowsProtocolError_WithoutEchoingModelText()
    {
        const string rawModelText = "not-json-sensitive-model-output";
        var (client, _, http) = Create((_, _) => Task.FromResult(JsonResponse(Envelope(rawModelText))));
        using var _ = http;

        var ex = await Assert.ThrowsAsync<VisionProtocolException>(() => client.AskAsync(Request("测试")));

        Assert.Equal("invalid_content_shape", ex.Code);
        Assert.DoesNotContain(rawModelText, ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MissingKey_ReturnsClarification_AndNeverSendsHttp()
    {
        var (client, handler, http) = Create(
            (_, _) => throw new InvalidOperationException("HTTP must not be called without a key."),
            apiKey: null);
        using var _ = http;

        var response = await client.AskAsync(Request("测试", new byte[] { 1, 2, 3 }, "image/png"));

        Assert.Equal(0, handler.Calls);
        Assert.NotNull(response.Answer);
        Assert.True(response.Answer!.NeedsClarification);
        Assert.Contains("OURSKY_VISION_API_KEY", response.Answer.VisibleText);
        Assert.Null(response.Plan);
        Assert.Null(response.Usage);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, "authentication")]
    [InlineData(HttpStatusCode.PaymentRequired, "insufficient_balance")]
    [InlineData(HttpStatusCode.TooManyRequests, "rate_limited")]
    [InlineData(HttpStatusCode.InternalServerError, "server_error")]
    public async Task HttpFailure_MapsToSafeCategory_WithoutSecretOrBody(HttpStatusCode status, string expectedCategory)
    {
        const string serverBody = "server-echo-should-not-appear unit-test-not-a-real-key";
        var (client, handler, http) = Create((_, _) => Task.FromResult(JsonResponse(serverBody, status)));
        using var _ = http;

        var ex = await Assert.ThrowsAsync<VisionServiceException>(() => client.AskAsync(Request("测试")));

        Assert.Equal(expectedCategory, ex.Category);
        Assert.Equal((int)status, ex.StatusCode);
        Assert.DoesNotContain("unit-test-not-a-real-key", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(serverBody, ex.Message, StringComparison.Ordinal);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("unit-test-not-a-real-key", handler.Authorization!.Parameter);
    }

    [Fact]
    public async Task NetworkFailure_IsWrappedWithoutInnerMessageOrSecret()
    {
        var (client, _, http) = Create((_, _) => throw new HttpRequestException("network detail unit-test-not-a-real-key"));
        using var _ = http;

        var ex = await Assert.ThrowsAsync<VisionServiceException>(() => client.AskAsync(Request("测试")));

        Assert.Equal("network", ex.Category);
        Assert.Null(ex.StatusCode);
        Assert.DoesNotContain("unit-test-not-a-real-key", ex.Message, StringComparison.Ordinal);
        Assert.IsType<HttpRequestException>(ex.InnerException);
    }

    [Fact]
    public async Task Timeout_IsMappedToTimeoutCategory()
    {
        var (client, _, http) = Create(
            async (_, ct) =>
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                return new HttpResponseMessage(HttpStatusCode.OK);
            },
            timeout: TimeSpan.FromMilliseconds(60));
        using var _ = http;

        var ex = await Assert.ThrowsAsync<VisionServiceException>(() => client.AskAsync(Request("测试")));

        Assert.Equal("timeout", ex.Category);
        Assert.Null(ex.StatusCode);
        Assert.Contains("超时", ex.Message);
    }
}
