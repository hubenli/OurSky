using OurSky.Annotations;
using OurSky.Desktop;
using Xunit;

namespace OurSky.Tests.Unit;

public class CompanionCommandsTests
{
    [Theory]
    [InlineData("把屏幕标注去掉", "ClearAnnotations", "All")]
    [InlineData("标注全部去掉", "ClearAnnotations", "All")]
    [InlineData("清除屏幕上的标注", "ClearAnnotations", "All")]
    [InlineData("清除这块屏幕的标注", "ClearAnnotations", "CurrentScreen")]
    [InlineData("麻烦把两块屏幕标注都清掉", "ClearAnnotations", "All")]
    public void ParsesClearAnnotations(string text, string kind, string scope)
    {
        var command = CompanionCommands.Parse(text);
        Assert.NotNull(command);
        Assert.Equal(kind, command!.Kind.ToString());
        Assert.Equal(scope, command.Scope.ToString());
    }

    [Theory]
    [InlineData("字幕大一点", "CaptionLarger")]
    [InlineData("把字幕调小", "CaptionSmaller")]
    [InlineData("字幕跟随光标", "CaptionFollowCursor")]
    [InlineData("字幕放到中间", "CaptionCenter")]
    [InlineData("字幕放底部", "CaptionBottom")]
    [InlineData("字幕回到浮条下面", "CaptionBelowBar")]
    public void ParsesCaptionCommands(string text, string kind)
    {
        var command = CompanionCommands.Parse(text);
        Assert.NotNull(command);
        Assert.Equal(kind, command!.Kind.ToString());
    }

    [Theory]
    [InlineData("看上面那个屏幕", "LookAbove")]
    [InlineData("回到刚刚那个屏幕", "LookPrevious")]
    [InlineData("切换到另一块屏幕", "LookOther")]
    [InlineData("看主屏", "LookPrimary")]
    public void ParsesScreenSwitch(string text, string kind)
    {
        var command = CompanionCommands.Parse(text);
        Assert.NotNull(command);
        Assert.Equal(kind, command!.Kind.ToString());
    }

    [Theory]
    [InlineData("打个箭头", "AddArrow")]
    [InlineData("圈出来", "CircleExisting")]
    [InlineData("画个圈", "CircleExisting")]
    public void ParsesShapeCommands(string text, string kind)
    {
        var command = CompanionCommands.Parse(text);
        Assert.NotNull(command);
        Assert.Equal(kind, command!.Kind.ToString());
    }

    [Theory]
    [InlineData("清除标注后打开记事本")]
    [InlineData("打开微信")]
    [InlineData("不要把标注去掉")]
    [InlineData("无需清除标注")]
    [InlineData("先别切换屏幕")]
    public void DoesNotStealNormalTasks(string text)
        => Assert.Null(CompanionCommands.Parse(text));

    [Theory]
    [InlineData("把微信圈出来", AnnotationShape.Circle)]
    [InlineData("用箭头指出开始按钮", AnnotationShape.Arrow)]
    [InlineData("在开始按钮贴个便签", AnnotationShape.Note)]
    [InlineData("加个备注说明", AnnotationShape.Note)]
    [InlineData("屏幕上有什么", AnnotationShape.Rectangle)]
    public void AnnotationShapesFromRequest(string text, AnnotationShape shape)
        => Assert.Equal(shape, AnnotationShapes.FromRequest(text));

    [Fact]
    public void CaptionSettings_ChangesSizeAndPlacement()
    {
        var settings = new CaptionSettings();
        Assert.Equal(15, settings.FontSize);
        Assert.True(settings.Larger());
        Assert.Equal(18, settings.FontSize);
        Assert.True(settings.Smaller());
        Assert.Equal(15, settings.FontSize);
        settings.Place(CaptionPlacement.FollowCursor);
        Assert.Equal(CaptionPlacement.FollowCursor, settings.Placement);
        while (settings.Larger()) { }
        Assert.False(settings.Larger());
        while (settings.Smaller()) { }
        Assert.False(settings.Smaller());
    }

    [Fact]
    public void ScreenSelector_DescribeKnownDirections()
    {
        Assert.Equal("上面", ScreenSelector.Describe(ScreenDirection.Above));
        Assert.Equal("主", ScreenSelector.Describe(ScreenDirection.Primary));
    }

    [Fact]
    public void ScreenSelector_PickAboveMonitor()
    {
        var primary = new OurSky.Capture.DisplayGeometry(new OurSky.Sessions.SourceId("d1"), "主", 0, 0, 1920, 1080, true, 1, 1);
        var above = new OurSky.Capture.DisplayGeometry(new OurSky.Sessions.SourceId("d2"), "上", 0, -1080, 1920, 1080, false, 1, 1);
        var picked = ScreenSelector.Pick([primary, above], primary.Id, ScreenDirection.Above);
        Assert.NotNull(picked);
        Assert.Equal("d2", picked!.Id.Value);
    }
}
