using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>
/// 真机 WGC 采集测试（WgcCaptureSmokeTests、PlatformCapabilityProbeTests）。
/// 这两类测试都会在同一进程内启动 Windows.Graphics.Capture 会话抓取主屏；xUnit 默认按测试类并行，
/// 两个 WGC 会话并发时会挂起（已复现：--blame-hang-timeout 下 Sequence XML 显示两个测试同时 Completed=False）。
/// 这里把真机 WGC 测试放进禁用并行化的集合，串行执行，避免并发抓屏互相卡死。
/// </summary>
[CollectionDefinition("RealScreenCapture", DisableParallelization = true)]
public sealed class RealScreenCaptureCollection
{
}
