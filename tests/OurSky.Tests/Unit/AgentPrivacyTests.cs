using OurSky.Capture;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>S3-B：逐应用隐私规则与窗口遮罩（默认全 Allow；排除/仅观察；像素遮罩只涂黑指定区域）。</summary>
[Collection("EnvironmentVariables")]
public class AgentPrivacyTests
{
    [Fact]
    public void DefaultPolicy_AllowsEverything()
    {
        Assert.Equal(0, AgentPrivacyPolicy.Default.RuleCount);
        Assert.False(AgentPrivacyPolicy.Default.HasExclusions);
        Assert.Equal(AppPrivacyMode.Allow, AgentPrivacyPolicy.Default.ModeFor("notepad"));
        Assert.True(AgentPrivacyPolicy.Default.AllowsInput("notepad"));
        Assert.True(AgentPrivacyPolicy.Default.AllowsObservation("notepad"));
        Assert.Equal(0, AgentPrivacyPolicy.Parse(null).RuleCount);
        Assert.Equal(0, AgentPrivacyPolicy.Parse("   ").RuleCount);
    }

    [Fact]
    public void Parse_UnderstandsDelimitersPathsAliases_AndNormalizesNames()
    {
        var policy = AgentPrivacyPolicy.Parse(
            "wechat=exclude; C:\\Program Files\\Notepad++\\notepad++.exe:observe；银行=排除，允许=allow");
        Assert.Equal(4, policy.RuleCount);
        Assert.True(policy.IsExcluded("wechat"));
        Assert.True(policy.IsExcluded("WeChat.exe"));
        Assert.True(policy.IsExcluded("C:\\Program Files\\Tencent\\WeChat\\WeChat.exe"));
        Assert.True(policy.IsObserveOnly("notepad++"));
        Assert.True(policy.IsObserveOnly("NOTEPAD++"));
        Assert.Equal(AppPrivacyMode.Exclude, policy.ModeFor("银行"));
        Assert.Equal(AppPrivacyMode.Allow, policy.ModeFor("允许"));
        Assert.Equal(AppPrivacyMode.Exclude, policy.ModeFor("银行.exe"));
        Assert.False(policy.AllowsInput("银行"));
        Assert.False(policy.AllowsInput("wechat"));
        Assert.True(policy.AllowsObservation("wechat") is false); // 排除：连观察也不允许
        Assert.False(policy.IsExcluded("notepad++"));             // 仅观察不是排除
        Assert.True(policy.AllowsObservation("notepad++"));
    }

    [Fact]
    public void ObserveOnly_AllowsObservation_ButBlocksInput()
    {
        var policy = AgentPrivacyPolicy.Parse("notepad=observe");
        Assert.True(policy.IsObserveOnly("notepad"));
        Assert.False(policy.IsExcluded("notepad"));
        Assert.True(policy.AllowsObservation("notepad"));
        Assert.False(policy.AllowsInput("notepad"));
    }

    [Fact]
    public void UnknownName_GetsAllow_AndEmptyKeysAreIgnored()
    {
        var policy = AgentPrivacyPolicy.Parse("=exclude; ; =observe; chrome=exclude");
        Assert.Equal(1, policy.RuleCount);
        Assert.Equal(AppPrivacyMode.Allow, policy.ModeFor(""));
        Assert.Equal(AppPrivacyMode.Allow, policy.ModeFor("unknown"));
        Assert.True(policy.IsExcluded("chrome"));
    }

    [Fact]
    public void Masker_BlacksOutRegionOnly_ClipsToBounds()
    {
        const int w = 4, h = 4;
        var pixels = Enumerable.Repeat((byte)255, w * h * 4).ToArray();
        var painted = WindowMasker.Apply(pixels, w, h, [new ChangedRegion(1, 1, 2, 2)]);
        Assert.Equal(4, painted);
        // (0,0) 未遮罩
        Assert.NotEqual(0, pixels[0]);
        // (1,1) 与 (2,2) 被清 0
        var idx11 = (1 * w + 1) * 4;
        var idx22 = (2 * w + 2) * 4;
        Assert.Equal(0, pixels[idx11]);
        Assert.Equal(0, pixels[idx22 + 3]);
        // 越界矩形被裁剪，不抛异常
        var painted2 = WindowMasker.Apply(pixels, w, h, [new ChangedRegion(-10, -10, 100, 100)]);
        Assert.Equal(w * h, painted2);
        // 非法参数不抛异常
        Assert.Equal(0, WindowMasker.Apply(new byte[2], 4, 4, [new ChangedRegion(0, 0, 4, 4)]));
        Assert.Equal(0, WindowMasker.Apply(pixels, 0, 0, [new ChangedRegion(0, 0, 1, 1)]));
    }

    [Fact]
    public void Masker_ToImageRegion_MapsDesktopPhysicalToPixels()
    {
        var transform = new CoordinateTransform(ScaleX: 1, ScaleY: 1, CropOriginX: 0, CropOriginY: 0,
            DesktopOriginX: 0, DesktopOriginY: 0, DpiScaleX: 2, DpiScaleY: 2);
        var region = WindowMasker.ToImageRegion(100, 200, 300, 400, transform);
        Assert.Equal(new ChangedRegion(100, 200, 200, 200), region);

        var half = new CoordinateTransform(0.5, 0.5, 0, 0, 0, 0, 1, 1);
        var scaled = WindowMasker.ToImageRegion(100, 200, 300, 400, half);
        Assert.Equal(50, scaled.X);
        Assert.Equal(100, scaled.Width);
        Assert.Equal(100, scaled.Y);
        Assert.Equal(100, scaled.Height);
    }

    [Fact]
    public void WindowMasker_EmptyRegions_NoChanges()
    {
        var pixels = Enumerable.Repeat((byte)7, 16).ToArray();
        Assert.Equal(0, WindowMasker.Apply(pixels, 2, 2, []));
        Assert.Equal(0, WindowMasker.Apply(pixels, 2, 2, [new ChangedRegion(0, 0, 0, 0)]));
        Assert.All(pixels, v => Assert.Equal(7, v));
    }

    [Fact]
    public void FromEnvironment_ParsesRules_AndDefaultsToEmpty()
    {
        var previous = Environment.GetEnvironmentVariable(AgentPrivacyPolicy.Env);
        try
        {
            Environment.SetEnvironmentVariable(AgentPrivacyPolicy.Env, null);
            Assert.Equal(0, AgentPrivacyPolicy.FromEnvironment().RuleCount);
            Environment.SetEnvironmentVariable(AgentPrivacyPolicy.Env, "notepad=exclude");
            var policy = AgentPrivacyPolicy.FromEnvironment();
            Assert.True(policy.IsExcluded("notepad"));
        }
        finally { Environment.SetEnvironmentVariable(AgentPrivacyPolicy.Env, previous); }
    }

    [Fact]
    public void Active_IsTheSingleSource_ForMaskListAndInputRejection()
    {
        // 三处消费方（WGC 遮罩 / ListWindows 过滤 / TargetAsync 输入拒绝）必须读同一个 Active 实例。
        var guard = new AgentPrivacyPolicy(
            new Dictionary<string, AppPrivacyMode>(StringComparer.OrdinalIgnoreCase) { ["notepad"] = AppPrivacyMode.Exclude });
        var previousOverride = AgentPrivacyPolicy.Active;
        AgentPrivacyPolicy.OverrideForTests(guard);
        try
        {
            // 同一实例：三处判定必须一致（exclude 时全部拒绝/遮罩）
            Assert.Same(guard, AgentPrivacyPolicy.Active);
            Assert.True(AgentPrivacyPolicy.Active.IsExcluded("notepad"));
            Assert.False(AgentPrivacyPolicy.Active.AllowsObservation("notepad"));
            Assert.False(AgentPrivacyPolicy.Active.AllowsInput("notepad"));

            // 运行期切换覆盖后，三处都必须立刻看到同一新策略（不允许某一处读旧 FromEnvironment 结果）
            var observe = new AgentPrivacyPolicy(
                new Dictionary<string, AppPrivacyMode>(StringComparer.OrdinalIgnoreCase) { ["notepad"] = AppPrivacyMode.ObserveOnly });
            AgentPrivacyPolicy.OverrideForTests(observe);
            Assert.Same(observe, AgentPrivacyPolicy.Active);
            Assert.True(AgentPrivacyPolicy.Active.AllowsObservation("notepad"));
            Assert.False(AgentPrivacyPolicy.Active.AllowsInput("notepad"));

            // Current 必须等价于 Active（兼容旧名，不允许分叉）
            Assert.Same(AgentPrivacyPolicy.Active, AgentPrivacyPolicy.Current);
        }
        finally
        {
            AgentPrivacyPolicy.OverrideForTests(null);
            Assert.NotSame(guard, AgentPrivacyPolicy.Active);
        }
    }

    [Fact]
    public void Active_IsStable_AndIgnoresRuntimeEnvironmentChanges()
    {
        // 规则必须启动前给定：运行期改环境变量不会改变 Active（已验证过；此处固定语义，防止改成每帧 FromEnvironment）。
        var before = AgentPrivacyPolicy.Active;
        var previous = Environment.GetEnvironmentVariable(AgentPrivacyPolicy.Env);
        try
        {
            Environment.SetEnvironmentVariable(AgentPrivacyPolicy.Env, "notepad=exclude;wechat=exclude");
            var after = AgentPrivacyPolicy.Active;
            Assert.Same(before, after); // 同一实例，不重新读环境
            Assert.False(after.IsExcluded("wechat")); // 新规则未生效（当前策略未被覆盖时）
        }
        finally { Environment.SetEnvironmentVariable(AgentPrivacyPolicy.Env, previous); }
    }
}
