using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>
/// 修改进程级环境变量的测试（OURSKY_AGENT_* / OURS 各类开关）不能与其它测试并行：
/// 已复现 AgentModeTests 在并行时读到 PermissionPolicyTests 设置的 OURS_ 同名变量而失败。
/// 这些测试类统一放进本集合，xUnit 会串行执行它们。
/// </summary>
[CollectionDefinition("EnvironmentVariables", DisableParallelization = true)]
public sealed class EnvironmentVariableCollection
{
}
