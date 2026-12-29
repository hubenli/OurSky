using System.IO;
using OurSky.Desktop;
using Xunit;

namespace OurSky.Tests.Unit;

/// <summary>视觉细节：字幕字号/位置记忆（只存 UI 配置；默认值不变；损坏/越界回退默认）。</summary>
[Collection("EnvironmentVariables")]
public class CaptionSettingsStoreTests
{
    private static string TempPath()
        => Path.Combine(Path.GetTempPath(), "oursky-caption-" + Guid.NewGuid().ToString("N"), "ui-settings.json");

    [Fact]
    public void LoadFrom_MissingFile_ReturnsDefaults()
    {
        var loaded = CaptionSettingsStore.LoadFrom(TempPath());
        Assert.Equal(15, loaded.FontSize);
        Assert.Equal(CaptionPlacement.BelowBar, loaded.Placement);
    }

    [Fact]
    public void SaveTo_ThenLoadFrom_RoundTrips()
    {
        var path = TempPath();
        var dir = Path.GetDirectoryName(path)!;
        try
        {
            var settings = new CaptionSettings();
            Assert.True(settings.Larger());
            settings.Place(CaptionPlacement.Center);

            CaptionSettingsStore.SaveTo(settings, path);
            Assert.True(File.Exists(path));

            var loaded = CaptionSettingsStore.LoadFrom(path);
            Assert.Equal(settings.FontSize, loaded.FontSize);
            Assert.Equal(CaptionPlacement.Center, loaded.Placement);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void LoadFrom_CorruptJson_ReturnsDefaults()
    {
        var path = TempPath();
        var dir = Path.GetDirectoryName(path)!;
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, "not-json {{{");
            var loaded = CaptionSettingsStore.LoadFrom(path);
            Assert.Equal(15, loaded.FontSize);
            Assert.Equal(CaptionPlacement.BelowBar, loaded.Placement);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData(999, 34)]
    [InlineData(-5, 12)]
    public void LoadFrom_OutOfRangeFontIndex_IsClamped(int index, double expected)
    {
        var path = TempPath();
        var dir = Path.GetDirectoryName(path)!;
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(path, "{\"fontIndex\":" + index + ",\"placement\":\"Bogus\"}");
            var loaded = CaptionSettingsStore.LoadFrom(path);
            Assert.Equal(expected, loaded.FontSize);
            Assert.Equal(CaptionPlacement.BelowBar, loaded.Placement);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void ResolvePath_HonorsEnvironmentOverride()
    {
        var prev = Environment.GetEnvironmentVariable(CaptionSettingsStore.PathEnv);
        try
        {
            var expected = TempPath();
            Environment.SetEnvironmentVariable(CaptionSettingsStore.PathEnv, expected);
            Assert.Equal(expected, CaptionSettingsStore.ResolvePath());
        }
        finally { Environment.SetEnvironmentVariable(CaptionSettingsStore.PathEnv, prev); }
    }
}
