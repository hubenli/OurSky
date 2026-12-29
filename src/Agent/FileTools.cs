using System.IO;
using System.Text;
using System.Text.Json;

namespace OurSky.Agent;

/// <summary>文件工具授权范围。读/写根分别限制；凭据类名称与系统敏感目录即使在根内也拒绝。</summary>
internal sealed record FileToolOptions(IReadOnlyList<string> ReadRoots, IReadOnlyList<string> WriteRoots)
{
    public static FileToolOptions ForCurrentUser()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new FileToolOptions([profile], Array.Empty<string>());
    }

    public FileToolOptions WithWriteRoots(params string[] roots) => this with { WriteRoots = roots };
}

internal static class FileToolSet
{
    public static void Register(ToolRegistry registry, FileToolOptions options, bool confirmWrites = false)
    {
        var policy = new FilePathPolicy(options);
        registry.Register(ToolSchemas.Define("list_dir", "列出授权目录内的直接子项（不递归）。", ToolRisk.ReadOnly,
            ("path", "string", "目录路径，必须在授权读根内", true)), new ListDirTool(policy));
        registry.Register(ToolSchemas.Define("search_files", "在授权目录中按文件名包含 pattern 搜索（递归、跳过凭据/系统目录）。", ToolRisk.ReadOnly,
            ("root", "string", "搜索根目录，必须在授权读根内", true), ("pattern", "string", "文件名包含的文本", true), ("maxResults", "integer", "最大返回数量，默认50，最多500", false)), new SearchFilesTool(policy));
        registry.Register(ToolSchemas.Define("read_file", "读取授权范围内文本文件；支持 maxChars 截断并返回 truncated。", ToolRisk.ReadOnly,
            ("path", "string", "文本文件路径，必须在授权读根内", true), ("maxChars", "integer", "最多读取字符数，默认20000", false)), new ReadFileTool(policy));
        registry.Register(ToolSchemas.Define("write_new_file", "在授权写目录内新建文本文件；绝不覆盖已有文件。", confirmWrites ? ToolRisk.Irreversible : ToolRisk.StateChanging,
            ("path", "string", "新文件完整路径，必须在授权写根内且不存在", true), ("content", "string", "完整文本内容", true)), new WriteNewFileTool(policy));
        registry.Register(ToolSchemas.Define("replace_text", "修改已有文本文件：oldText 必须在文件中恰好出现一次；需用户确认后执行。", ToolRisk.Irreversible,
            ("path", "string", "已有文本文件完整路径，必须在授权写根内", true), ("oldText", "string", "必须在文件中唯一出现一次的原文本", true), ("newText", "string", "替换后的文本", true)), new ReplaceTextTool(policy));
    }
}

internal sealed class FileToolException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

internal sealed class FilePathPolicy
{
    // 仅保留通用的凭据/系统目录；不列出其他工具或项目的私有文件名。
    // .dsh 是代理运行时的状态目录，可能含凭据，按凭据目录处理。
    private static readonly HashSet<string> DeniedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ssh", ".gnupg", ".aws", ".azure", ".dsh",
        "AppData", "Windows", "Program Files", "Program Files (x86)", "ProgramData", "$Recycle.Bin", "System Volume Information"
    };

    private static readonly HashSet<string> DeniedFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        ".env", ".netrc", ".git-credentials", "credentials.json", "credentials.yaml", "secrets.json",
        "id_rsa", "id_ed25519", "id_ecdsa"
    };

    private static readonly string[] DeniedExtensions = [".pfx", ".pem", ".key", ".cer", ".crt", ".kdbx"];

    private readonly string[] _readRoots;
    private readonly string[] _writeRoots;

    public FilePathPolicy(FileToolOptions options)
    {
        _readRoots = NormalizeRoots(options.ReadRoots);
        _writeRoots = NormalizeRoots(options.WriteRoots);
    }

    private static string[] NormalizeRoots(IEnumerable<string> roots)
        => roots.Where(r => !string.IsNullOrWhiteSpace(r)).Select(r => Path.TrimEndingDirectorySeparator(Path.GetFullPath(r))).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    public string ResolveRead(string path) => Resolve(path, _readRoots, "读取");
    public string ResolveWrite(string path) => Resolve(path, _writeRoots, "写入");

    private static string Resolve(string path, string[] roots, string verb)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new FileToolException("invalid_path", "路径不能为空。");
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { throw new FileToolException("invalid_path", "路径格式无效。"); }
        var current = roots.FirstOrDefault(root => full.Equals(root, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
        if (current == null)
            throw new FileToolException("outside_roots", $"目标不在允许{verb}的目录范围内。");
        var relative = Path.GetRelativePath(current, full);
        var segments = relative.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            if (segment.Contains(':') || DeniedDirectories.Contains(segment) || IsCredentialFile(segment))
                throw new FileToolException("denied_path", "该路径属于凭据、配置密钥或系统敏感区域，已拒绝。");
            current = Path.Combine(current, segment);
            if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new FileToolException("reparse_point", "拒绝访问符号链接/重解析点。");
        }
        return full;
    }

    public static bool IsDeniedName(string name) => DeniedDirectories.Contains(name) || IsCredentialFile(name);

    private static bool IsCredentialFile(string name)
    {
        if (DeniedFiles.Contains(name)) return true;
        if (name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)) return true;
        return DeniedExtensions.Any(ext => name.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    }
}

internal static class FileToolJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public static string RequiredString(JsonElement args, string name)
    {
        if (!args.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String)
            throw new FileToolException("invalid_arguments", $"缺少字符串参数「{name}」。");
        return property.GetString()!;
    }
    public static string? OptionalString(JsonElement args, string name)
        => args.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    public static int OptionalInt(JsonElement args, string name, int fallback)
        => args.TryGetProperty(name, out var p) && p.TryGetInt32(out var value) ? value : fallback;
    public static ToolExecution Ok(string summary, object data) => new(ToolOutcome.Succeeded, summary, JsonSerializer.SerializeToElement(data, Options));
    public static ToolExecution Fail(FileToolException ex) => new(ToolOutcome.Failed, "文件工具失败。", Error: $"{ex.Code}: {ex.Message}");
}

internal sealed class ListDirTool(FilePathPolicy policy) : IToolExecutor
{
    public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        try
        {
            var path = policy.ResolveRead(FileToolJson.RequiredString(call.Arguments, "path"));
            if (!Directory.Exists(path)) return Task.FromResult(new ToolExecution(ToolOutcome.Failed, "目录不存在。", Error: "not_found"));
            var entries = new List<object>();
            foreach (var entry in Directory.EnumerateFileSystemEntries(path).OrderBy(e => e, StringComparer.OrdinalIgnoreCase))
            {
                token.ThrowIfCancellationRequested();
                var name = Path.GetFileName(entry);
                if (FilePathPolicy.IsDeniedName(name)) continue;
                try
                {
                    var isDir = Directory.Exists(entry);
                    var attributes = File.GetAttributes(entry);
                    if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                    entries.Add(new { name, kind = isDir ? "dir" : "file", size = isDir ? 0L : new FileInfo(entry).Length });
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            return Task.FromResult(FileToolJson.Ok($"列出 {entries.Count} 项。", new { path, entries }));
        }
        catch (FileToolException ex) { return Task.FromResult(FileToolJson.Fail(ex)); }
    }
}

internal sealed class SearchFilesTool(FilePathPolicy policy) : IToolExecutor
{
    public Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        try
        {
            var root = policy.ResolveRead(FileToolJson.RequiredString(call.Arguments, "root"));
            var pattern = FileToolJson.RequiredString(call.Arguments, "pattern").Trim();
            if (pattern.Length is 0 or > 200) throw new FileToolException("invalid_arguments", "pattern 长度必须为 1–200。");
            var max = Math.Clamp(FileToolJson.OptionalInt(call.Arguments, "maxResults", 50), 1, 500);
            if (!Directory.Exists(root)) return Task.FromResult(new ToolExecution(ToolOutcome.Failed, "搜索根目录不存在。", Error: "not_found"));
            var matches = new List<string>();
            var stack = new Stack<string>(); stack.Push(root);
            while (stack.Count > 0 && matches.Count < max)
            {
                token.ThrowIfCancellationRequested();
                var dir = stack.Pop();
                IEnumerable<string> children;
                try { children = Directory.EnumerateFileSystemEntries(dir); } catch (UnauthorizedAccessException) { continue; } catch (IOException) { continue; }
                foreach (var entry in children)
                {
                    token.ThrowIfCancellationRequested();
                    var name = Path.GetFileName(entry);
                    if (FilePathPolicy.IsDeniedName(name)) continue;
                    FileAttributes attrs; try { attrs = File.GetAttributes(entry); } catch { continue; }
                    if ((attrs & FileAttributes.ReparsePoint) != 0) continue;
                    if ((attrs & FileAttributes.Directory) != 0) { stack.Push(entry); continue; }
                    if (name.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                    {
                        matches.Add(Path.GetRelativePath(root, entry).Replace('\\', '/'));
                        if (matches.Count >= max) break;
                    }
                }
            }
            matches.Sort(StringComparer.OrdinalIgnoreCase);
            return Task.FromResult(FileToolJson.Ok($"找到 {matches.Count} 个匹配文件。", new { root, pattern, matches, count = matches.Count }));
        }
        catch (FileToolException ex) { return Task.FromResult(FileToolJson.Fail(ex)); }
    }
}

internal sealed class ReadFileTool(FilePathPolicy policy) : IToolExecutor
{
    public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        try
        {
            var path = policy.ResolveRead(FileToolJson.RequiredString(call.Arguments, "path"));
            if (!File.Exists(path)) return new ToolExecution(ToolOutcome.Failed, "文件不存在。", Error: "not_found");
            var maxChars = Math.Clamp(FileToolJson.OptionalInt(call.Arguments, "maxChars", 20000), 1, 200000);
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 8192, true);
            var probe = new byte[Math.Min(8192, (int)Math.Min(stream.Length, 8192))];
            var read = await stream.ReadAsync(probe, token).ConfigureAwait(false);
            for (var i = 0; i < read; i++) if (probe[i] == 0) return new ToolExecution(ToolOutcome.Failed, "不支持二进制文件。", Error: "binary_file");
            stream.Position = 0;
            using var reader = new StreamReader(stream, new UTF8Encoding(false, false), detectEncodingFromByteOrderMarks: true);
            var buffer = new char[maxChars + 1];
            var count = 0;
            while (count < buffer.Length)
            {
                var n = await reader.ReadAsync(buffer.AsMemory(count, buffer.Length - count), token).ConfigureAwait(false);
                if (n == 0) break;
                count += n;
            }
            var truncated = count > maxChars;
            var content = new string(buffer, 0, Math.Min(count, maxChars));
            return FileToolJson.Ok(truncated ? $"读取 {maxChars} 字符（已截断）。" : $"读取 {count} 字符。",
                new { path, content, truncated, length = count });
        }
        catch (FileToolException ex) { return FileToolJson.Fail(ex); }
        catch (DecoderFallbackException) { return new ToolExecution(ToolOutcome.Failed, "文件不是可读取文本。", Error: "decode_error"); }
    }
}

internal sealed class WriteNewFileTool(FilePathPolicy policy) : IToolExecutor
{
    public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        try
        {
            var path = policy.ResolveWrite(FileToolJson.RequiredString(call.Arguments, "path"));
            var content = FileToolJson.RequiredString(call.Arguments, "content");
            if (Directory.Exists(path)) return new ToolExecution(ToolOutcome.Failed, "目标是一个目录。", Error: "is_directory");
            if (File.Exists(path)) return new ToolExecution(ToolOutcome.Failed, "目标文件已存在；write_new_file 不覆盖已有文件。", Error: "already_exists");
            var parent = Path.GetDirectoryName(path);
            if (string.IsNullOrEmpty(parent)) return new ToolExecution(ToolOutcome.Failed, "目标路径无效。", Error: "invalid_path");
            Directory.CreateDirectory(parent);
            var bytes = Encoding.UTF8.GetBytes(content);
            try
            {
                await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, true);
                await stream.WriteAsync(bytes, token).ConfigureAwait(false);
            }
            catch (IOException)
            {
                return new ToolExecution(ToolOutcome.Failed, "目标文件已存在或正在被占用；未覆盖。", Error: "already_exists");
            }
            return FileToolJson.Ok($"已新建文件（{bytes.Length} 字节）。", new { path, bytes = bytes.Length });
        }
        catch (FileToolException ex) { return FileToolJson.Fail(ex); }
    }
}

internal sealed class ReplaceTextTool(FilePathPolicy policy) : IToolExecutor
{
    public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        string? tempPath = null;
        try
        {
            var path = policy.ResolveWrite(FileToolJson.RequiredString(call.Arguments, "path"));
            var oldText = FileToolJson.RequiredString(call.Arguments, "oldText");
            var newText = FileToolJson.RequiredString(call.Arguments, "newText");
            if (oldText.Length == 0) return new ToolExecution(ToolOutcome.Failed, "oldText 不能为空。", Error: "invalid_arguments");
            if (!File.Exists(path)) return new ToolExecution(ToolOutcome.Failed, "文件不存在。", Error: "not_found");
            if (new FileInfo(path).Length > 4 * 1024 * 1024) return new ToolExecution(ToolOutcome.Failed, "文件过大，暂不支持文本替换。", Error: "too_large");
            var originalBytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
            if (!TextFileCodec.TryDecode(originalBytes, out var original, out var encoding, out var preamble))
                return new ToolExecution(ToolOutcome.Failed, "文件不是可识别的文本编码，未修改。", Error: "decode_error");
            var occurrences = 0;
            for (var index = 0; (index = original.IndexOf(oldText, index, StringComparison.Ordinal)) >= 0; index += oldText.Length) occurrences++;
            if (occurrences != 1)
                return new ToolExecution(ToolOutcome.Failed, occurrences == 0 ? "未找到要替换的文本。" : "要替换的文本出现多次，无法唯一确定修改位置。",
                    Error: occurrences == 0 ? "old_text_not_found" : "old_text_not_unique");
            var at = original.IndexOf(oldText, StringComparison.Ordinal);
            var updated = original[..at] + newText + original[(at + oldText.Length)..];
            if (!TextFileCodec.TryEncode(updated, encoding, preamble, out var updatedBytes))
                return new ToolExecution(ToolOutcome.Failed, "替换后的文本无法用原文件编码表示，未修改。", Error: "encoding_fallback");
            // 读取后到写入前若文件被其他程序改动，放弃覆盖而不是覆盖他人的修改。
            var currentBytes = await File.ReadAllBytesAsync(path, token).ConfigureAwait(false);
            if (!currentBytes.AsSpan().SequenceEqual(originalBytes))
                return new ToolExecution(ToolOutcome.Failed, "文件在修改期间被其他程序改动，未写入。请重新读取后再试。", Error: "file_changed");
            var directory = Path.GetDirectoryName(path) ?? throw new FileToolException("invalid_path", "目标路径无效。");
            tempPath = Path.Combine(directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
            await File.WriteAllBytesAsync(tempPath, updatedBytes, token).ConfigureAwait(false);
            File.Move(tempPath, path, overwrite: true);
            tempPath = null;
            return FileToolJson.Ok($"已更新 1 处文本（{original.Length}→{updated.Length} 字符，保持原编码）。",
                new { path, replacements = 1, beforeChars = original.Length, afterChars = updated.Length, oldText, newText, encoding = encoding.WebName });
        }
        catch (FileToolException ex) { return FileToolJson.Fail(ex); }
        catch (IOException ex)
        {
            return new ToolExecution(ToolOutcome.Failed, "写入文件失败，原文件未替换。", Error: "io_error: " + ex.Message);
        }
        finally
        {
            if (tempPath is not null)
                try { File.Delete(tempPath); } catch { /* 临时文件清理失败不影响结果 */ }
        }
    }
}

/// <summary>
/// 文本编码检测/回写：识别 BOM 与严格 UTF-8，非 UTF-8 时按 GB18030 处理；
/// 不认识的字节序列拒绝编辑，避免静默损坏原文件。
/// </summary>
internal static class TextFileCodec
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly UTF8Encoding Utf8NoBom = new(false, true);
    private static readonly Encoding Gb18030Strict;

    static TextFileCodec()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Gb18030Strict = Encoding.GetEncoding(54936, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
    }

    internal static bool TryDecode(byte[] bytes, out string text, out Encoding encoding, out byte[] preamble)
    {
        text = "";
        encoding = Utf8NoBom;
        preamble = [];
        try
        {
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            {
                encoding = new UTF8Encoding(true, true);
                preamble = [0xEF, 0xBB, 0xBF];
                text = StrictUtf8.GetString(bytes, 3, bytes.Length - 3);
                return true;
            }
            if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0 && bytes[3] == 0)
            {
                encoding = new UTF32Encoding(false, true, true);
                preamble = [0xFF, 0xFE, 0, 0];
                text = encoding.GetString(bytes, 4, bytes.Length - 4);
                return true;
            }
            if (bytes.Length >= 4 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            {
                encoding = new UTF32Encoding(true, true, true);
                preamble = [0, 0, 0xFE, 0xFF];
                text = encoding.GetString(bytes, 4, bytes.Length - 4);
                return true;
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            {
                encoding = new UnicodeEncoding(false, true, true);
                preamble = [0xFF, 0xFE];
                text = encoding.GetString(bytes, 2, bytes.Length - 2);
                return true;
            }
            if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            {
                encoding = new UnicodeEncoding(true, true, true);
                preamble = [0xFE, 0xFF];
                text = encoding.GetString(bytes, 2, bytes.Length - 2);
                return true;
            }
            try
            {
                text = StrictUtf8.GetString(bytes);
                return true;
            }
            catch (DecoderFallbackException)
            {
                // 非 UTF-8：按 GB18030 读取（Windows 中文环境常见编码），仍失败则拒绝。
                text = Gb18030Strict.GetString(bytes);
                encoding = Encoding.GetEncoding(54936);
                return true;
            }
        }
        catch (DecoderFallbackException) { return false; }
        catch (ArgumentException) { return false; }
    }

    internal static bool TryEncode(string text, Encoding encoding, byte[] preamble, out byte[] bytes)
    {
        bytes = [];
        try
        {
            Encoding encoder = encoding.CodePage == 54936 ? Gb18030Strict
                : encoding.CodePage == 65001 ? (preamble.Length > 0 ? new UTF8Encoding(true, true) : Utf8NoBom)
                : encoding;
            var body = encoder.GetBytes(text);
            if (preamble.Length == 0) { bytes = body; return true; }
            bytes = new byte[preamble.Length + body.Length];
            preamble.CopyTo(bytes, 0);
            body.CopyTo(bytes, preamble.Length);
            return true;
        }
        catch (EncoderFallbackException) { return false; }
    }
}
