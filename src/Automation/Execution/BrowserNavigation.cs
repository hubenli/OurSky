using System.Text.RegularExpressions;

namespace OurSky.Automation.Execution;

internal static partial class BrowserNavigation
{
    internal const string DefaultBrowser = "默认浏览器";
    private const string Browser = @"谷歌浏览器|Google\s*Chrome|Chrome浏览器|Chrome|谷歌|Microsoft\s*Edge|Edge浏览器|Edge|微软浏览器|Firefox|火狐浏览器|火狐|默认浏览器|浏览器";
    private const string Prefix = @"^(?:请(?:你)?|麻烦(?:你)?|我想)?\s*(?:帮我|给我|替我)?\s*";
    private const string Open = @"(?:打开|访问|进入|导航到|跳转到)\s*(?:一下\s*)?";

    [GeneratedRegex(Prefix + @"(?:(?:在|用|使用)\s*(?<browser>" + Browser + @")\s*(?:里|中|上)?\s*[，,]?\s*|(?<browser>" + Browser + @")\s*)?" + Open + @"(?<site>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RequestPattern();

    [GeneratedRegex(@"^(?:在|用|使用)?\s*(?<browser>" + Browser + @")\s*(?:里面|里|中|就行|吧|即可)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BrowserReply();

    [GeneratedRegex(Prefix + @"(?:在|用|使用)\s*(?<browser>" + Browser + @")\s*(?:里|中|上)?\s*" + Open + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex IncompleteRequest();

    [GeneratedRegex(Prefix + @"(?:(?:在|用|使用)\s*(?<browser>" + Browser + @")\s*(?:里|中|上)?\s*)?(?:上网搜|去搜|搜索|搜一下|查一下)\s*[:：]?\s*(?<query>.+)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SearchRequest();

    internal static string SearchAddress(string browser, string query)
    {
        var host = browser == "Google Chrome" ? "https://www.google.com/search?q=" : "https://www.bing.com/search?q=";
        return host + Uri.EscapeDataString(query.Trim());
    }

    public static DesktopCommand? Search(string input)
    {
        if (input.Length is 0 or > 512 || input.Any(char.IsControl)) return null;
        var match = SearchRequest().Match(Clean(input));
        if (!match.Success) return null;
        var query = match.Groups["query"].Value.Trim();
        if (query.Length == 0 || new[] { "然后", "并打开", "并把", "并告诉", "顺便", "并总结" }.Any(query.Contains)) return null;
        var browser = BrowserName(match.Groups["browser"].Value) ?? DefaultBrowser;
        return new(DesktopOperation.Navigate, browser, SearchAddress(browser, query));
    }

    public static string? MissingWebsite(string input) => BrowserName(IncompleteRequest().Match(Clean(input)).Groups["browser"].Value);

    public static string? BrowserName(string input)
    {
        var match = BrowserReply().Match(Clean(input));
        if (!match.Success) return null;
        var name = match.Groups["browser"].Value;
        return name is "浏览器" or DefaultBrowser ? DefaultBrowser : InstalledApps.CanonicalName(name);
    }

    public static DesktopCommand? Parse(string input, string? preferredBrowser = null)
    {
        if (input.Length > 2048 || input.Any(char.IsControl)) return null;
        var match = RequestPattern().Match(Clean(input));
        if (!match.Success) return null;
        var address = ResolveSite(Clean(match.Groups["site"].Value));
        if (address is null) return null;
        var browser = BrowserName(match.Groups["browser"].Value) ?? preferredBrowser ?? DefaultBrowser;
        return new DesktopCommand(DesktopOperation.Navigate, browser, address.AbsoluteUri);
    }

    public static Uri? ResolveSite(string target)
    {
        var alias = string.Concat(target.Where(c => !char.IsWhiteSpace(c))).ToLowerInvariant();
        foreach (var suffix in new[] { "官方网站首页", "官方网站", "官网首页", "官网", "网页版", "网站" })
        {
            if (!alias.EndsWith(suffix, StringComparison.Ordinal)) continue;
            alias = alias[..^suffix.Length].TrimEnd('的');
            break;
        }
        if (alias is "gpt" or "chatgpt" or "chatgpt.com") return new("https://chatgpt.com/");
        if (alias == "openai") return new("https://openai.com/");
        if (alias == "deepseek") return new("https://chat.deepseek.com/");

        if (target.Any(char.IsWhiteSpace) || target.Contains('\\')) return null;
        if (!target.Contains("://", StringComparison.Ordinal) &&
            new[] { ".exe", ".bat", ".cmd", ".lnk", ".ps1", ".msi" }.Any(s => target.EndsWith(s, StringComparison.OrdinalIgnoreCase)))
            return null;
        var candidate = target.Contains("://", StringComparison.Ordinal) ? target : $"https://{target}";
        return SafeWebUri(candidate, out var address) ? address : null;
    }

    public static bool SafeWebUri(string? text, out Uri? address)
    {
        return Uri.TryCreate(text, UriKind.Absolute, out address)
            && address.Scheme is "https" or "http"
            && address.HostNameType is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6
            && address.Host.Contains('.') && string.IsNullOrEmpty(address.UserInfo);
    }

    private static string Clean(string input)
    {
        var trimmed = input.Trim().TrimEnd('。', '！', '？', '，', '!', '?').Trim();
        if (trimmed.EndsWith("好吗", StringComparison.Ordinal)) return trimmed[..^2].TrimEnd();
        return trimmed;
    }
}
