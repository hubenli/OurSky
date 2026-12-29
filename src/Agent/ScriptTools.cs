using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace OurSky.Agent;

/// <summary>单次临时脚本沙箱选项；这些是单次工具调用的资源/超时保护，不是任务级预算。</summary>
internal sealed record ScriptSandboxOptions
{
    public string ArtifactRoot { get; init; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OurSky", "agent-sandbox");
    /// <summary>留空时由 ToolLocator 按「环境变量 → PATH → 注册表 → 常见目录」自动解析。</summary>
    public string PythonPath { get; init; } = "";
    public string NodePath { get; init; } = "";
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(30);
    public long MemoryLimitBytes { get; init; } = 256L * 1024 * 1024;
    public int MaxOutputChars { get; init; } = 65536;
    public int MaxParallelScripts { get; init; } = 2;
}

internal static class ScriptToolSet
{
    public static void Register(ToolRegistry registry, ScriptSandboxOptions options)
    {
        var sandbox = new ScriptSandbox(options);
        registry.Register(ToolSchemas.Define("run_python",
            "在一次性离线受限子进程运行模型提供的 Python 脚本（仅标准库）；返回 exitCode/stdout/stderr/artifacts。参数 code，可选 arguments 字符串数组。",
            ToolRisk.StateChanging, ("code", "string", "要运行的完整 Python 标准库脚本正文", true), ("arguments", "array", "可选命令行参数列表（字符串数组）", false)), new ScriptTool(sandbox, ScriptLanguage.Python));
        registry.Register(ToolSchemas.Define("run_node",
            "在一次性离线受限子进程运行模型提供的 Node(CommonJS) 脚本；返回 exitCode/stdout/stderr/artifacts。参数 code，可选 arguments 字符串数组。",
            ToolRisk.StateChanging, ("code", "string", "要运行的完整 Node CommonJS 脚本正文", true), ("arguments", "array", "可选命令行参数列表（字符串数组）", false)), new ScriptTool(sandbox, ScriptLanguage.Node));
    }
}

internal enum ScriptLanguage { Python, Node }

internal sealed class ScriptTool(ScriptSandbox sandbox, ScriptLanguage language) : IToolExecutor
{
    public async Task<ToolExecution> ExecuteAsync(ToolCall call, CancellationToken token)
    {
        string code;
        List<string> args = new();
        try
        {
            code = FileToolJson.RequiredString(call.Arguments, "code");
            if (call.Arguments.TryGetProperty("arguments", out var a) && a.ValueKind == JsonValueKind.Array)
                foreach (var item in a.EnumerateArray())
                    if (item.ValueKind == JsonValueKind.String) args.Add(item.GetString()!);
        }
        catch (FileToolException ex) { return new ToolExecution(ToolOutcome.Failed, "脚本参数无效。", Error: ex.Code); }
        return await sandbox.RunAsync(language, code, args, token).ConfigureAwait(false);
    }
}

internal sealed class ScriptSandbox(ScriptSandboxOptions options)
{
    private readonly SemaphoreSlim _slots = new(Math.Max(1, options.MaxParallelScripts), Math.Max(1, options.MaxParallelScripts));

    private const string PythonGuard = """
import builtins, os, sys, runpy, socket, subprocess, importlib.abc
root = os.path.realpath(os.environ.get('OURSKY_SANDBOX_ROOT', ''))
def _inside(p):
    try:
        rp = os.path.realpath(os.fspath(p))
        return rp == root or rp.startswith(root + os.sep)
    except Exception:
        return False
def _deny_net(*a, **k):
    raise PermissionError('network disabled by OurSky sandbox')
class _NoSocket(socket.socket):
    def __init__(self, *a, **k):
        raise PermissionError('network disabled by OurSky sandbox')
socket.socket = _NoSocket
socket.create_connection = _deny_net
socket.getaddrinfo = _deny_net
socket.gethostbyname = _deny_net
def _deny_proc(*a, **k):
    raise PermissionError('child processes disabled by OurSky sandbox')
os.system = _deny_proc
os.popen = _deny_proc
for _n in ('Popen', 'call', 'check_call', 'check_output', 'run'):
    if hasattr(subprocess, _n):
        setattr(subprocess, _n, _deny_proc)
_real_open = builtins.open
def _guarded_open(file, mode='r', *a, **k):
    if isinstance(file, (str, bytes, os.PathLike)) and not _inside(file):
        raise PermissionError('filesystem access outside sandbox is disabled')
    return _real_open(file, mode, *a, **k)
builtins.open = _guarded_open
try:
    import io
    io.open = _guarded_open
except Exception:
    pass
_real_os_open = os.open
def _guarded_os_open(path, flags, *a, **k):
    if not _inside(path):
        raise PermissionError('filesystem access outside sandbox is disabled')
    return _real_os_open(path, flags, *a, **k)
os.open = _guarded_os_open
_BLOCKED_MODULES = ('ctypes', 'subprocess', 'socket', 'urllib', 'http', 'ftplib', 'smtplib',
                    'telnetlib', 'ssl', 'webbrowser', 'multiprocessing', '_socket')
class _BlockImports(importlib.abc.MetaPathFinder):
    def find_spec(self, fullname, path=None, target=None):
        if fullname.split('.')[0] in _BLOCKED_MODULES:
            raise PermissionError('module disabled by OurSky sandbox: ' + fullname)
        return None
sys.meta_path.insert(0, _BlockImports())
script = sys.argv[1]
sys.argv = [script] + sys.argv[2:]
sys.path.insert(0, os.path.dirname(script))
runpy.run_path(script, run_name='__main__')
""";

    private const string NodeGuard = """
'use strict';
const path = require('path');
const fs = require('fs');
const cp = require('child_process');
const root = path.resolve(process.env.OURSKY_SANDBOX_ROOT || '');
function deny(message) { return function () { throw new Error(message); }; }
const denyNet = deny('network disabled by OurSky sandbox');
try { const net = require('net'); net.Socket.prototype.connect = denyNet; net.connect = denyNet; net.createConnection = denyNet; } catch { }
try { const dns = require('dns'); dns.lookup = denyNet; dns.resolve = denyNet; if (dns.promises) { dns.promises.lookup = denyNet; dns.promises.resolve = denyNet; } } catch { }
try { const http = require('http'); http.request = denyNet; http.get = denyNet; } catch { }
try { const https = require('https'); https.request = denyNet; https.get = denyNet; } catch { }
try { globalThis.fetch = denyNet; } catch { }
const denyProc = deny('child processes disabled by OurSky sandbox');
for (const k of ['spawn', 'exec', 'execFile', 'fork', 'spawnSync', 'execSync', 'execFileSync']) cp[k] = denyProc;
function check(p) {
    if (typeof p !== 'string' && !Buffer.isBuffer(p)) return;
    const r = path.resolve(p.toString());
    if (r !== root && !r.startsWith(root + path.sep)) throw new Error('filesystem access outside sandbox is disabled');
}
for (const k of ['readFileSync', 'writeFileSync', 'appendFileSync', 'readdirSync', 'statSync', 'lstatSync', 'existsSync', 'unlinkSync', 'mkdirSync', 'rmSync', 'copyFileSync', 'renameSync']) {
    const orig = fs[k];
    if (typeof orig === 'function') fs[k] = function (p, ...rest) { check(p); return orig.call(fs, p, ...rest); };
}
for (const k of ['readFile', 'writeFile', 'appendFile', 'readdir', 'stat', 'lstat', 'unlink', 'mkdir', 'rm', 'copyFile', 'rename']) {
    const orig = fs[k];
    if (typeof orig === 'function') fs[k] = function (p, ...rest) {
        try { check(p); } catch (e) { const cb = rest[rest.length - 1]; if (typeof cb === 'function') { process.nextTick(() => cb(e)); return; } throw e; }
        return orig.call(fs, p, ...rest);
    };
}
if (fs.promises) {
    for (const k of ['readFile', 'writeFile', 'appendFile', 'readdir', 'stat', 'lstat', 'unlink', 'mkdir', 'rm', 'copyFile', 'rename']) {
        const orig = fs.promises[k];
        if (typeof orig === 'function') fs.promises[k] = async function (p, ...rest) { check(p); return orig.call(fs.promises, p, ...rest); };
    }
}
""";

    public async Task<ToolExecution> RunAsync(ScriptLanguage language, string code, IReadOnlyList<string> args, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(code) || code.Length > 200_000)
            return new ToolExecution(ToolOutcome.Failed, "脚本正文为空或过长。", Error: "invalid_code");
        if (args.Count > 32 || args.Any(a => a.Length > 2000)) return new ToolExecution(ToolOutcome.Failed, "脚本参数过多或过长。", Error: "invalid_arguments");
        var executable = language == ScriptLanguage.Python
            ? (string.IsNullOrWhiteSpace(options.PythonPath) ? ToolLocator.FindPython() : options.PythonPath)
            : (string.IsNullOrWhiteSpace(options.NodePath) ? ToolLocator.FindNode() : options.NodePath);
        if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
        {
            var hint = language == ScriptLanguage.Python
                ? "请设置环境变量 OURSKY_AGENT_PYTHON 或安装 Python。"
                : "请设置环境变量 OURSKY_AGENT_NODE 或安装 Node.js。";
            return new ToolExecution(ToolOutcome.Failed, "脚本运行时不存在。" + hint, Error: "runtime_missing");
        }

        await _slots.WaitAsync(token).ConfigureAwait(false);
        var sandboxPath = Path.Combine(options.ArtifactRoot, Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(options.ArtifactRoot);
            var sandbox = sandboxPath;
            var sandboxId = Path.GetFileName(sandbox);
            var internalDir = Path.Combine(sandbox, ".oursky");
            Directory.CreateDirectory(internalDir);
            var scriptName = language == ScriptLanguage.Python ? "script.py" : "script.cjs";
            var guardName = language == ScriptLanguage.Python ? "_guard.py" : "_guard.cjs";
            var scriptPath = Path.Combine(internalDir, scriptName);
            var guardPath = Path.Combine(internalDir, guardName);
            await File.WriteAllTextAsync(scriptPath, code, new UTF8Encoding(false), token).ConfigureAwait(false);
            await File.WriteAllTextAsync(guardPath, language == ScriptLanguage.Python ? PythonGuard : NodeGuard, new UTF8Encoding(false), token).ConfigureAwait(false);

            var arguments = new List<string>();
            if (language == ScriptLanguage.Python)
            {
                arguments.AddRange(["-I", "-B", "-X", "utf8", guardPath, scriptPath]);
            }
            else
            {
                arguments.AddRange(["--require", guardPath, scriptPath]);
            }
            arguments.AddRange(args);

            var psi = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = false,
                CreateNoWindow = true, WorkingDirectory = sandbox, StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false)
            };
            if (language == ScriptLanguage.Python)
            {
                psi.ArgumentList.Add("-I"); psi.ArgumentList.Add("-B"); psi.ArgumentList.Add("-X"); psi.ArgumentList.Add("utf8");
                psi.ArgumentList.Add(guardPath); psi.ArgumentList.Add(scriptPath);
            }
            else
            {
                psi.ArgumentList.Add("--require"); psi.ArgumentList.Add(guardPath); psi.ArgumentList.Add(scriptPath);
            }
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment.Clear();
            psi.Environment["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
            psi.Environment["SystemDrive"] = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";
            psi.Environment["PATH"] = Path.GetDirectoryName(executable) ?? "";
            psi.Environment["TEMP"] = sandbox; psi.Environment["TMP"] = sandbox;
            psi.Environment["HOME"] = sandbox; psi.Environment["USERPROFILE"] = sandbox;
            psi.Environment["OURSKY_SANDBOX_ROOT"] = sandbox;
            psi.Environment["PYTHONIOENCODING"] = "utf-8";
            psi.Environment["NODE_DISABLE_COLORS"] = "1";

            var sw = Stopwatch.StartNew();
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动受限脚本进程。");
            using var job = WindowsJob.TryCreate(options.MemoryLimitBytes);
            job?.TryAssign(process);
            var outTask = ReadLimitedAsync(process.StandardOutput, options.MaxOutputChars);
            var errTask = ReadLimitedAsync(process.StandardError, options.MaxOutputChars);
            var timeout = options.Timeout <= TimeSpan.Zero ? TimeSpan.FromSeconds(30) : options.Timeout;
            var timedOut = false;
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(timeout);
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                timedOut = !token.IsCancellationRequested;
                try { job?.Terminate(); } catch { }
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
                try { await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch { }
                if (!timedOut) throw;
            }
            var stdout = await outTask.ConfigureAwait(false);
            var stderr = await errTask.ConfigureAwait(false);
            sw.Stop();
            var exitCode = process.HasExited ? process.ExitCode : -1;
            var artifacts = new List<object>();
            try
            {
                foreach (var file in Directory.EnumerateFiles(sandbox, "*", SearchOption.AllDirectories)
                    .Where(f => !f.StartsWith(internalDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                {
                    var info = new FileInfo(file);
                    artifacts.Add(new { name = Path.GetRelativePath(sandbox, file).Replace('\\', '/'), size = info.Length });
                }
            }
            catch (IOException) { }
            var error = timedOut ? "timeout" : exitCode == 0 ? null : "nonzero_exit";
            var toolOutcome = error is null ? ToolOutcome.Succeeded : ToolOutcome.Failed;
            var summary = timedOut ? $"脚本超时（{options.Timeout.TotalSeconds:0.###}s）已终止。"
                : exitCode == 0 ? $"脚本完成，退出码 0，产物 {artifacts.Count} 个。"
                : $"脚本退出码 {exitCode}。";
            var data = JsonSerializer.SerializeToElement(new
            {
                language = language == ScriptLanguage.Python ? "python" : "node",
                sandboxId, exitCode, stdout = stdout.Text, stderr = stderr.Text,
                truncatedStdout = stdout.Truncated, truncatedStderr = stderr.Truncated,
                artifacts, durationMs = sw.ElapsedMilliseconds,
                isolation = new { note = "语言内守卫（非 OS 级隔离）；OS 级写隔离方案见 docs/00 总纲 P2-B1 与架构决策。" }
            }, FileToolJson.Options);
            return new ToolExecution(toolOutcome, summary, data, error);
        }
        finally
        {
            try { if (Directory.Exists(sandboxPath)) Directory.Delete(sandboxPath, recursive: true); } catch { /* 清理失败不影响结果 */ }
            _slots.Release();
        }
    }

    private static async Task<(string Text, bool Truncated)> ReadLimitedAsync(StreamReader reader, int cap)
    {
        cap = Math.Clamp(cap, 1, 1_048_576);
        var builder = new StringBuilder();
        var buffer = new char[4096];
        var truncated = false;
        while (true)
        {
            int n;
            try { n = await reader.ReadAsync(buffer.AsMemory()).ConfigureAwait(false); }
            catch (IOException) { break; }
            if (n <= 0) break;
            var room = cap - builder.Length;
            if (room > 0)
            {
                var take = Math.Min(room, n);
                builder.Append(buffer, 0, take);
                if (take < n) truncated = true;
            }
            else truncated = true;
        }
        return (builder.ToString(), truncated);
    }
}

/// <summary>Windows Job Object 保护：单进程/作业内存上限，关闭句柄即杀掉作业内全部进程。</summary>
internal sealed class WindowsJob : IDisposable
{
    private const uint ExtendedLimitInfoClass = 9;
    private const uint LimitProcessMemory = 0x00000100;
    private const uint LimitJobMemory = 0x00000200;
    private const uint LimitKillOnJobClose = 0x00002000;
    private IntPtr _handle;

    private WindowsJob(IntPtr handle) { _handle = handle; }

    public static WindowsJob? TryCreate(long memoryBytes)
    {
        var handle = CreateJobObjectW(IntPtr.Zero, null);
        if (handle == IntPtr.Zero) return null;
        var info = new JobObjectExtendedLimitInformation
        {
            BasicLimitInformation = new JobObjectBasicLimitInformation
            {
                LimitFlags = LimitProcessMemory | LimitJobMemory | LimitKillOnJobClose
            },
            ProcessMemoryLimit = (UIntPtr)(ulong)memoryBytes,
            JobMemoryLimit = (UIntPtr)(ulong)memoryBytes
        };
        var size = Marshal.SizeOf<JobObjectExtendedLimitInformation>();
        if (!SetInformationJobObject(handle, ExtendedLimitInfoClass, ref info, (uint)size))
        {
            CloseHandle(handle);
            return null;
        }
        return new WindowsJob(handle);
    }

    public bool TryAssign(Process process)
    {
        if (_handle == IntPtr.Zero) return false;
        try { return AssignProcessToJobObject(_handle, process.Handle); }
        catch { return false; }
    }

    public void Terminate()
    {
        if (_handle != IntPtr.Zero) TerminateJobObject(_handle, 134);
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        CloseHandle(_handle);
        _handle = IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectBasicLimitInformation
    {
        public long PerProcessUserTimeLimit;
        public long PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize;
        public UIntPtr MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass;
        public uint SchedulingClass;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters
    {
        public ulong ReadOperationCount; public ulong WriteOperationCount; public ulong OtherOperationCount;
        public ulong ReadTransferCount; public ulong WriteTransferCount; public ulong OtherTransferCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct JobObjectExtendedLimitInformation
    {
        public JobObjectBasicLimitInformation BasicLimitInformation;
        public IoCounters IoInfo;
        public UIntPtr ProcessMemoryLimit;
        public UIntPtr JobMemoryLimit;
        public UIntPtr PeakProcessMemoryUsed;
        public UIntPtr PeakJobMemoryUsed;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObjectW(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, uint infoClass, ref JobObjectExtendedLimitInformation info, uint length);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool TerminateJobObject(IntPtr job, uint exitCode);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr handle);
}
