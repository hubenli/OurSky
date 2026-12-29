using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace OurSky.Agent;

internal sealed record BrowserToolOptions
{
    /// <summary>留空时由 ToolLocator 查找 msedge.exe（环境变量 → PATH → 注册表 → 常见目录）。</summary>
    public string EdgePath { get; init; } = "";
    public string UserDataDir { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OurSky", "AgentBrowserProfile");
    public bool Headless { get; init; }
    public string[] AdditionalArguments { get; init; } = [];
    /// <summary>搜索页地址前缀（默认 Bing）。</summary>
    public string SearchBaseUrl { get; init; } = "https://www.bing.com/search?q=";
    public int DefaultReadChars { get; init; } = 12000;
    public int MaxInteractive { get; init; } = 80;
    public TimeSpan NavigateTimeout { get; init; } = TimeSpan.FromSeconds(20);
    /// <summary>单条 CDP 命令（含启动/连接/握手）的有界超时；对端不回复时抛 browser_timeout，避免无限挂住。</summary>
    public TimeSpan CommandTimeout { get; init; } = TimeSpan.FromSeconds(30);
}

internal sealed class BrowserToolException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

internal static class BrowserToolSet
{
    public static void Register(ToolRegistry registry, BrowserAutomation browser)
    {
        registry.Register(ToolSchemas.Define("browser_open", "在专用浏览器打开 http/https 页面并等待加载；返回 url/title。", ToolRisk.StateChanging,
            ("url", "string", "以 http:// 或 https:// 开头的完整页面地址", true)), new BrowserTool(browser, "open"));
        registry.Register(ToolSchemas.Define("browser_search", "在专用浏览器用 Bing 搜索 query 并等待结果页；返回 url/title。", ToolRisk.StateChanging,
            ("query", "string", "搜索关键词", true)), new BrowserTool(browser, "search"));
        registry.Register(ToolSchemas.Define("browser_read_page", "读取当前页真实 DOM：url/title/正文文本/可交互元素索引(id, tag, role, text, href/value 等)。", ToolRisk.ReadOnly,
            ("maxChars", "integer", "正文最多返回字符数，默认12000，最多100000", false)), new BrowserTool(browser, "read"));
        registry.Register(ToolSchemas.Define("browser_click", "点击最近一次 browser_read_page 返回的 element 索引（如 e3），触发真实 DOM click。", ToolRisk.StateChanging,
            ("element", "string", "最近一次 browser_read_page 返回的交互元素索引，例如 e3", true))
            with { ClassifyRisk = browser.ClickRisk, NeedsObservation = true, ObservationHint = "browser_read_page" }, new BrowserTool(browser, "click"));
        registry.Register(ToolSchemas.Define("browser_type", "向最近一次 browser_read_page 返回的可编辑 element 索引填入 text（替换其值并触发 input/change）。", ToolRisk.StateChanging,
            ("element", "string", "最近一次 browser_read_page 返回的可编辑元素索引，例如 e2", true), ("text", "string", "要填入的完整文本", true))
            with { NeedsObservation = true, ObservationHint = "browser_read_page" }, new BrowserTool(browser, "type"));
    }
}

internal sealed class BrowserTool(BrowserAutomation browser, string action) : IToolExecutor
{
    public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        try
        {
            var (summary, data) = action switch
            {
                "open" => await browser.OpenAsync(FileToolJson.RequiredString(call.Arguments, "url"), token),
                "search" => await browser.SearchAsync(FileToolJson.RequiredString(call.Arguments, "query"), token),
                "read" => await browser.ReadAsync(Math.Clamp(FileToolJson.OptionalInt(call.Arguments, "maxChars", browser.DefaultReadChars), 1, 100000), token),
                "click" => await browser.ClickAsync(FileToolJson.RequiredString(call.Arguments, "element"), token),
                "type" => await browser.TypeAsync(FileToolJson.RequiredString(call.Arguments, "element"), FileToolJson.RequiredString(call.Arguments, "text"), token),
                _ => throw new BrowserToolException("invalid_action", "未知浏览器动作。")
            };
            return new ToolExecution(ToolOutcome.Succeeded, summary, data);
        }
        catch (FileToolException ex) { return new ToolExecution(ToolOutcome.Failed, "浏览器参数无效。", Error: ex.Code); }
        catch (BrowserToolException ex) { return new ToolExecution(ToolOutcome.Failed, ex.Message, Error: ex.Code); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return new ToolExecution(ToolOutcome.Failed, "浏览器操作超时。", Error: "browser_timeout"); }
    }
}

internal sealed partial class BrowserAutomation(BrowserToolOptions options) : IAsyncDisposable
{
    private static string BuildSnapshotScript(int maxInteractive) => $$"""
(() => {
  document.querySelectorAll('[data-oursky-id]').forEach(e => e.removeAttribute('data-oursky-id'));
  const items = [];
  const selector = 'a[href],button,input,textarea,select,[role="button"],[role="link"],[role="textbox"],[role="checkbox"],[role="tab"],[contenteditable="true"]';
  let n = 0;
  for (const el of document.querySelectorAll(selector)) {
    if (el.type === 'password') continue;
    const r = el.getBoundingClientRect();
    const s = getComputedStyle(el);
    if (r.width <= 1 || r.height <= 1 || s.display === 'none' || s.visibility === 'hidden') continue;
    const id = 'e' + (++n);
    el.setAttribute('data-oursky-id', id);
    const tag = el.tagName.toLowerCase();
    const text = (el.innerText || el.getAttribute('aria-label') || el.getAttribute('title') || el.getAttribute('placeholder') || el.getAttribute('name') || el.value || '').replace(/\s+/g, ' ').trim().slice(0, 120);
    const item = { id, tag, role: (el.getAttribute('role') || '').trim(), text };
    if (el.form && el.type === 'submit') item.submit = true;
    if (el.href) item.href = String(el.href).slice(0, 500);
    if (tag === 'input') { item.type = el.type || 'text'; item.name = el.name || ''; item.placeholder = el.placeholder || ''; item.value = String(el.value || ''); }
    if (tag === 'textarea') { item.value = String(el.value || ''); item.placeholder = el.placeholder || ''; }
    if (tag === 'select') { item.value = String(el.value || ''); }
    if (tag === 'textarea' || el.isContentEditable) item.editable = true;
    if (el.disabled || el.getAttribute('aria-disabled') === 'true') item.disabled = true;
    items.push(item);
    if (items.length >= {{maxInteractive}}) break;
  }
  const text = document.body ? (document.body.innerText || '') : (document.documentElement.innerText || '');
  return JSON.stringify({ url: location.href, title: document.title, text, interactive: items });
})()
""";

    private const int MaxBufferedEvents = 256;
    private readonly SemaphoreSlim _gate = new(1, 1);
    // 浏览器是单个共享会话：所有公开工具动作（含 browser_read_page）经 _operationGate 串行，
    // 保证 _clicks 与页面 data-oursky-id 索引只在一次调用内读写，避免并发只读互相覆盖。
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly HttpClient _http = new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
    private Process? _process;
    private ClientWebSocket? _socket;
    private int _nextId;
    private volatile Dictionary<string, ToolRisk> _clicks = new();
    private readonly BoundedEventBuffer _pendingEvents = new(MaxBufferedEvents);
    internal int PendingEventCount => _pendingEvents.Count;
    internal string[] DrainEvents() => _pendingEvents.Drain();

    internal int DefaultReadChars => options.DefaultReadChars;
    internal int MaxInteractive => options.MaxInteractive;

    internal ToolRisk ClickRisk(ToolCall call)
    {
        var id = FileToolJson.RequiredString(call.Arguments, "element");
        return _clicks.GetValueOrDefault(id, ToolRisk.Irreversible);
    }

    public static string SearchUrl(string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 512) throw new BrowserToolException("invalid_query", "搜索词为空或过长。");
        return "https://www.bing.com/search?q=" + Uri.EscapeDataString(query.Trim());
    }

    private string InstanceSearchUrl(string query)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 512) throw new BrowserToolException("invalid_query", "搜索词为空或过长。");
        return options.SearchBaseUrl + Uri.EscapeDataString(query.Trim());
    }

    // 每个公开动作都串行执行，保证 DOM 快照中的索引与点击/输入在同一把锁内一致。
    private async Task<T> SerializedAsync<T>(Func<Task<T>> action, CancellationToken token)
    {
        await _operationGate.WaitAsync(token).ConfigureAwait(false);
        try { return await action().ConfigureAwait(false); }
        finally { _operationGate.Release(); }
    }

    public Task<(string Summary, JsonElement Data)> OpenAsync(string url, CancellationToken token)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo))
            throw new BrowserToolException("invalid_url", "只允许 http/https 页面地址。");
        return SerializedAsync(() => NavigateAsync(uri.AbsoluteUri, token), token);
    }

    public Task<(string Summary, JsonElement Data)> SearchAsync(string query, CancellationToken token)
        => SerializedAsync(() => NavigateAsync(InstanceSearchUrl(query), token), token);

    private async Task<(string Summary, JsonElement Data)> NavigateAsync(string url, CancellationToken token)
    {
        _clicks = new();
        await EnsureStartedAsync(token).ConfigureAwait(false);
        var nav = await SendAsync("Page.navigate", new { url }, token).ConfigureAwait(false);
        if (nav.TryGetProperty("errorText", out var error) && !string.IsNullOrWhiteSpace(error.GetString()))
            throw new BrowserToolException("navigation_failed", "页面导航失败：" + error.GetString());
        var (pageUrl, title) = await WaitReadyAsync(token).ConfigureAwait(false);
        var data = JsonSerializer.SerializeToElement(new { url = pageUrl, title }, FileToolJson.Options);
        return ($"已打开页面「{title}」。", data);
    }

    public Task<(string Summary, JsonElement Data)> ReadAsync(int maxChars, CancellationToken token)
        => SerializedAsync(async () =>
        {
            var raw = await EvaluateStringAsync(BuildSnapshotScript(options.MaxInteractive), token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var fullText = root.GetProperty("text").GetString() ?? "";
            var truncated = fullText.Length > maxChars;
            var text = truncated ? fullText[..maxChars] : fullText;
            var data = JsonSerializer.SerializeToElement(new
            {
                url = root.GetProperty("url").GetString() ?? "",
                title = root.GetProperty("title").GetString() ?? "",
                text,
                truncated,
                interactive = root.GetProperty("interactive").Clone()
            }, FileToolJson.Options);
            var count = root.GetProperty("interactive").GetArrayLength();
            _clicks = root.GetProperty("interactive").EnumerateArray().ToDictionary(
                el => el.GetProperty("id").GetString()!,
                el => el.TryGetProperty("submit", out _) || GuiToolSet.IsSensitiveLabel(el.GetProperty("text").GetString() ?? "")
                    ? ToolRisk.Irreversible : ToolRisk.StateChanging);
            return ($"读取页面「{root.GetProperty("title").GetString()}」：正文{(truncated ? "已截断" : "完整")}，可交互元素 {count} 个。", data);
        }, token);

    public Task<(string Summary, JsonElement Data)> ClickAsync(string element, CancellationToken token)
        => SerializedAsync(async () =>
        {
            RequireElementId(element);
            if (!_clicks.ContainsKey(element)) throw new BrowserToolException("stale_element", "请先读取页面，再点击真实元素。");
            _clicks = new();
            var idJson = JsonSerializer.Serialize(element);
            var expression = "(() => { const el=document.querySelector('[data-oursky-id=\"'+ " + idJson + " +'\"]');"
                + " if(!el) return JSON.stringify({ok:false,error:'element_not_found_or_stale'});"
                + " el.scrollIntoView({block:'center'}); el.focus(); el.click();"
                + " return JSON.stringify({ok:true,tag:el.tagName.toLowerCase(),text:(el.innerText||el.getAttribute('aria-label')||'').trim().slice(0,120)}); })()";
            var raw = await EvaluateStringAsync(expression, token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.GetProperty("ok").GetBoolean()) throw new BrowserToolException("stale_element", "元素索引不存在或页面已变化；请重新 browser_read_page。");
            await Task.Delay(200, token).ConfigureAwait(false);
            await WaitReadyAsync(token).ConfigureAwait(false);
            var data = JsonSerializer.SerializeToElement(new { clicked = element, tag = root.GetProperty("tag").GetString(), text = root.GetProperty("text").GetString() }, FileToolJson.Options);
            return ($"已点击元素 {element}。", data);
        }, token);

    public Task<(string Summary, JsonElement Data)> TypeAsync(string element, string text, CancellationToken token)
        => SerializedAsync(async () =>
        {
            RequireElementId(element);
            if (!_clicks.ContainsKey(element)) throw new BrowserToolException("stale_element", "请先读取页面，再输入。");
            if (text.Length > 10000) throw new BrowserToolException("invalid_text", "输入文本过长。");
            var expr = "(() => { const el=document.querySelector('[data-oursky-id=\"'+ " + JsonSerializer.Serialize(element) + " +'\"]');"
                + " if(!el || el.type==='password') return JSON.stringify({ok:false,error:'element_not_found_or_stale'});"
                + " el.scrollIntoView({block:'center'}); el.focus(); const text=" + JsonSerializer.Serialize(text) + ";"
                + " if(el.isContentEditable){ el.innerText=text; el.dispatchEvent(new InputEvent('input',{bubbles:true,inputType:'insertText',data:text})); }"
                + " else { const proto=Object.getPrototypeOf(el); const desc=Object.getOwnPropertyDescriptor(proto,'value')||Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value'); if(!desc||!desc.set) return JSON.stringify({ok:false,error:'not_editable'}); desc.set.call(el,text); el.dispatchEvent(new Event('input',{bubbles:true})); el.dispatchEvent(new Event('change',{bubbles:true})); }"
                + " return JSON.stringify({ok:true}); })()";
            var raw = await EvaluateStringAsync(expr, token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            if (!root.GetProperty("ok").GetBoolean())
                throw new BrowserToolException("not_editable_or_stale", "元素不存在、已过期或不可编辑；请重新 browser_read_page。");
            var data = JsonSerializer.SerializeToElement(new { element, typedChars = text.Length }, FileToolJson.Options);
            return ($"已向元素 {element} 填入 {text.Length} 个字符。", data);
        }, token);

    private static void RequireElementId(string element)
    {
        if (!ElementIdPattern().IsMatch(element)) throw new BrowserToolException("invalid_element", "element 必须是 browser_read_page 返回的 eN 索引。");
    }

    [GeneratedRegex(@"^e[1-9][0-9]{0,3}$")]
    private static partial Regex ElementIdPattern();

    private async Task EnsureStartedAsync(CancellationToken token)
    {
        if (_socket is { State: WebSocketState.Open }) return;
        await _gate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            if (_socket is { State: WebSocketState.Open }) return;
            var edgePath = string.IsNullOrWhiteSpace(options.EdgePath) ? ToolLocator.FindEdge() : options.EdgePath;
            if (string.IsNullOrWhiteSpace(edgePath) || !File.Exists(edgePath)) throw new BrowserToolException("browser_missing", "找不到专用浏览器可执行文件。请安装 Microsoft Edge 或设置 OURSky_AGENT_EDGE。");
            Directory.CreateDirectory(options.UserDataDir);
            var portFile = Path.Combine(options.UserDataDir, "DevToolsActivePort");
            try { if (File.Exists(portFile)) File.Delete(portFile); } catch { }
            var psi = new ProcessStartInfo(edgePath) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = options.UserDataDir };
            if (options.Headless) psi.ArgumentList.Add("--headless=new");
            foreach (var arg in new[] { "--remote-debugging-port=0", "--user-data-dir=" + options.UserDataDir, "--no-first-run", "--no-default-browser-check", "--remote-allow-origins=*", "--disable-features=msEdgeFirstRunExperience,msEdgeSyncPromo", "about:blank" })
                psi.ArgumentList.Add(arg);
            foreach (var arg in options.AdditionalArguments) psi.ArgumentList.Add(arg);
            _process = Process.Start(psi) ?? throw new BrowserToolException("browser_launch_failed", "无法启动专用浏览器。");
            var portDeadline = DateTime.UtcNow.AddSeconds(25);
            string? wsUrl = null;
            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(30));
            var connectToken = connectTimeout.Token;
            while (DateTime.UtcNow < portDeadline)
            {
                connectToken.ThrowIfCancellationRequested();
                if (File.Exists(portFile))
                {
                    try
                    {
                        var lines = await File.ReadAllLinesAsync(portFile, connectToken).ConfigureAwait(false);
                        if (lines.Length >= 1 && int.TryParse(lines[0], out var port) && port > 0)
                        {
                            var endpoints = $"http://127.0.0.1:{port}/json/list";
                            var body = await _http.GetStringAsync(endpoints, connectToken).ConfigureAwait(false);
                            using var doc = JsonDocument.Parse(body);
                            foreach (var target in doc.RootElement.EnumerateArray())
                            {
                                if (target.TryGetProperty("type", out var type) && type.GetString() == "page"
                                    && target.TryGetProperty("webSocketDebuggerUrl", out var ws) && ws.GetString() is { Length: > 0 } candidate)
                                { wsUrl = candidate; break; }
                            }
                            if (wsUrl is not null) break;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or HttpRequestException) { }
                }
                await Task.Delay(150, connectToken).ConfigureAwait(false);
            }
            if (wsUrl is null) throw new BrowserToolException("browser_launch_failed", "专用浏览器调试端口未就绪。");
            var socket = new ClientWebSocket();
            socket.Options.SetRequestHeader("Origin", "http://localhost");
            await socket.ConnectAsync(new Uri(wsUrl), connectToken).ConfigureAwait(false);
            _socket = socket;
            await SendCoreAsync("Runtime.enable", new { }, connectToken).ConfigureAwait(false);
            await SendCoreAsync("Page.enable", new { }, connectToken).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private async Task<(string Url, string Title)> WaitReadyAsync(CancellationToken token)
    {
        var deadline = DateTime.UtcNow + (options.NavigateTimeout > TimeSpan.Zero ? options.NavigateTimeout : TimeSpan.FromSeconds(20));
        while (DateTime.UtcNow < deadline)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var raw = await EvaluateStringAsync("JSON.stringify({state:document.readyState,url:location.href,title:document.title})", token).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(raw);
                if (doc.RootElement.GetProperty("state").GetString() == "complete"
                    && doc.RootElement.GetProperty("url").GetString() is { Length: > 0 } url && url != "about:blank")
                    return (url, doc.RootElement.GetProperty("title").GetString() ?? "");
            }
            catch (BrowserToolException) { }
            await Task.Delay(150, token).ConfigureAwait(false);
        }
        throw new BrowserToolException("browser_timeout", "等待页面完成超时。");
    }

    private async Task<string> EvaluateStringAsync(string expression, CancellationToken token)
    {
        var response = await SendAsync("Runtime.evaluate", new { expression, returnByValue = true, awaitPromise = true }, token).ConfigureAwait(false);
        if (response.TryGetProperty("exceptionDetails", out var exception))
            throw new BrowserToolException("script_exception", "页面脚本执行失败。");
        if (!response.TryGetProperty("result", out var result) || !result.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.String)
            throw new BrowserToolException("script_exception", "页面脚本未返回字符串结果。");
        return value.GetString()!;
    }

    private async Task<JsonElement> SendAsync(string method, object parameters, CancellationToken token)
    {
        using var sendTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        sendTimeout.CancelAfter(options.CommandTimeout > TimeSpan.Zero ? options.CommandTimeout : TimeSpan.FromSeconds(30));
        try
        {
            await EnsureStartedAsync(sendTimeout.Token).ConfigureAwait(false);
            await _gate.WaitAsync(sendTimeout.Token).ConfigureAwait(false);
            return await SendCoreAsync(method, parameters, sendTimeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // 有界超时：socket 对端不回复时不能无限挂住（真机 Edge 偶发卡死的根因）。
            throw new BrowserToolException("browser_timeout", "浏览器响应超时，已放弃本次操作。");
        }
        finally { _gate.Release(); }
    }

    private async Task<JsonElement> SendCoreAsync(string method, object parameters, CancellationToken token)
    {
        var socket = _socket ?? throw new BrowserToolException("browser_not_started", "浏览器尚未启动。");
        var id = Interlocked.Increment(ref _nextId);
        var payload = JsonSerializer.Serialize(new { id, method, @params = parameters });
        var bytes = Encoding.UTF8.GetBytes(payload);
        await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, token).ConfigureAwait(false);
        var buffer = new byte[65536];
        while (true)
        {
            using var message = new MemoryStream();
            while (true)
            {
                var received = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                if (received.MessageType == WebSocketMessageType.Close) throw new BrowserToolException("browser_closed", "专用浏览器连接已关闭。");
                message.Write(buffer, 0, received.Count);
                if (received.EndOfMessage) break;
            }
            var text = Encoding.UTF8.GetString(message.ToArray());
            using var doc = JsonDocument.Parse(text);
            if (!doc.RootElement.TryGetProperty("id", out var messageId) || !messageId.TryGetInt32(out var replyId) || replyId != id)
            {
                // CDP 事件（无 id 或 id 不匹配本次请求）不静默丢弃：放入有界缓冲，供诊断与事件轮询查看。
                BufferEvent(text);
                continue;
            }
            if (doc.RootElement.TryGetProperty("error", out var error))
                throw new BrowserToolException("cdp_error", "浏览器命令失败：" + (error.TryGetProperty("message", out var msg) ? msg.GetString() : "unknown"));
            return doc.RootElement.TryGetProperty("result", out var result) ? result.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
        }
    }

    private void BufferEvent(string raw)
    {
        _pendingEvents.Add(raw);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_socket is { State: WebSocketState.Open })
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try { await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", cts.Token).ConfigureAwait(false); } catch { }
            }
            _socket?.Dispose();
            _socket = null;
        }
        finally
        {
            if (_process is not null)
            {
                try { if (!_process.HasExited) _process.Kill(entireProcessTree: true); } catch { }
                try { _process.WaitForExit(3000); } catch { }
                _process.Dispose();
                _process = null;
            }
            _http.Dispose();
        }
    }
}
