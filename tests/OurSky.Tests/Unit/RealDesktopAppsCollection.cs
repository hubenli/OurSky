using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>
/// 真机应用/硬件测试集合（禁止并行）：
/// - AgentBrowserToolsTests：真实启动 headless Edge（真实 profile 目录、真实 CDP），全量并行高负载时偶发
///   browser_open 失败（trx 为证：Browser_ReusesPersistentProfileAcrossSessions 第二次启动失败）。
/// - AgentScriptSandboxTests 也会真实启动 Python 子进程。
/// 与 WGC 的真机采集类似，这类依赖外部进程的用例改为串行，避免资源竞争造成偶发失败。
/// </summary>
[CollectionDefinition("RealDesktopApps", DisableParallelization = true)]
public sealed class RealDesktopAppsCollection
{
}
