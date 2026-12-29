using System.Text;
using OurSky.Capture;

namespace OurSky.Diagnostics;

/// <summary>生成本机多屏坐标验收表（C2.2 / T2.3），不依赖模型。</summary>
public static class MultiMonitorCoordinateProbe
{
    public static string BuildMarkdown()
    {
        var sb = new StringBuilder();
        var now = DateTimeOffset.Now;
        sb.AppendLine("# 多屏坐标测试表");
        sb.AppendLine();
        sb.AppendLine("**用途**　P2 / C2.2：已知矩形经裁切、等比缩放、补边再反算；记录与真值的物理像素偏差。");
        sb.AppendLine($"**生成时间**　{now:yyyy-MM-dd HH:mm:ss} (Asia/Shanghai)");
        sb.AppendLine("**说明**　本表由本机枚举显示器几何并做确定性坐标 round-trip；不调用云端。");
        sb.AppendLine();

        var geos = ObservationSourceEnumerator.ListDisplayGeometries();
        sb.AppendLine("## 1. 显示器几何（物理像素）");
        sb.AppendLine();
        sb.AppendLine("| Id | 名称 | Left | Top | Width | Height | Primary | DPI scale |");
        sb.AppendLine("| --- | --- | ---: | ---: | ---: | ---: | --- | ---: |");
        foreach (var g in geos)
        {
            sb.AppendLine($"| `{g.Id}` | {g.DisplayName} | {g.Left} | {g.Top} | {g.Width} | {g.Height} | {(g.IsPrimary ? "是" : "否")} | {g.DpiScaleX:0.###} |");
        }

        if (geos.Count == 0)
        {
            sb.AppendLine("| （无） | | | | | | | |");
        }

        sb.AppendLine();
        sb.AppendLine("## 2. Letterbox 反算误差（逐角）");
        sb.AppendLine();
        sb.AppendLine("对每个显示器，将内容装入 1280×720 模型画布（等比+补边），取内容四角真值反算。");
        sb.AppendLine();
        sb.AppendLine("| 显示器 | 角 | 真值桌面(x,y) | 反算桌面(x,y) | |Δx| | |Δy| |");
        sb.AppendLine("| --- | --- | --- | --- | ---: | ---: |");

        foreach (var g in geos)
        {
            var t = CoordinateMapper.FromLetterbox(
                g.Width, g.Height, 1280, 720, g.Left, g.Top, g.DpiScaleX, g.DpiScaleY);

            var corners = new (string Name, double X, double Y)[]
            {
                ("左上", g.Left, g.Top),
                ("右上", g.Left + g.Width - 1, g.Top),
                ("左下", g.Left, g.Top + g.Height - 1),
                ("右下", g.Left + g.Width - 1, g.Top + g.Height - 1),
                ("中心", g.Left + g.Width / 2.0, g.Top + g.Height / 2.0),
            };

            foreach (var c in corners)
            {
                var img = CoordinateMapper.DesktopPhysicalToImage(c.X, c.Y, t);
                var back = CoordinateMapper.ImageToDesktopPhysical(img.X, img.Y, t);
                var dx = Math.Abs(back.X - c.X);
                var dy = Math.Abs(back.Y - c.Y);
                sb.AppendLine(
                    "| " + g.DisplayName
                    + " | " + c.Name
                    + " | (" + c.X.ToString("0.##") + "," + c.Y.ToString("0.##") + ")"
                    + " | (" + back.X.ToString("0.##") + "," + back.Y.ToString("0.##") + ")"
                    + " | " + dx.ToString("0.###")
                    + " | " + dy.ToString("0.###")
                    + " |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## 3. 负坐标 / 跨屏抽样");
        sb.AppendLine();
        var hasNegative = geos.Any(g => g.Left < 0 || g.Top < 0);
        sb.AppendLine(hasNegative
            ? "本机至少一块屏的原点为负（扩展屏在主屏左侧/上方）。上表 Left/Top 已体现。"
            : "本机当前所有屏 Left/Top ≥ 0；负坐标路径仍由单测覆盖（见 CoordinateMapperTests）。");

        sb.AppendLine();
        sb.AppendLine("## 4. DIP 映射抽查（主屏）");
        sb.AppendLine();
        var primary = geos.FirstOrDefault(g => g.IsPrimary) ?? geos.FirstOrDefault();
        if (primary is not null)
        {
            var t = new CoordinateTransform(1, 1, 0, 0, primary.Left, primary.Top, primary.DpiScaleX, primary.DpiScaleY);
            var deskX = primary.Left + 100;
            var deskY = primary.Top + 100;
            var dip = CoordinateMapper.DesktopPhysicalToWpfDip(deskX, deskY, t);
            var back = CoordinateMapper.WpfDipToDesktopPhysical(dip.X, dip.Y, t);
            sb.AppendLine("| 项目 | 值 |");
            sb.AppendLine("| --- | --- |");
            sb.AppendLine("| 主屏物理点 | (" + deskX + "," + deskY + ") |");
            sb.AppendLine("| → DIP | (" + dip.X.ToString("0.###") + "," + dip.Y.ToString("0.###") + ") |");
            sb.AppendLine("| → 回物理 | (" + back.X.ToString("0.###") + "," + back.Y.ToString("0.###") + ") |");
            sb.AppendLine("| |Δ| | (" + Math.Abs(back.X - deskX).ToString("0.###") + "," + Math.Abs(back.Y - deskY).ToString("0.###") + ") |");
        }

        sb.AppendLine();
        sb.AppendLine("## 5. 结论口径");
        sb.AppendLine();
        sb.AppendLine("- 坐标单测与模型定位分开计分（本表只含本地映射）。");
        sb.AppendLine("- 期望 round-trip 物理像素误差 ≪ 1px（浮点路径下通常 < 1e-6 量级）。");
        sb.AppendLine("- 窗口移动后应使用新帧的 CoordinateTransform；旧 FrameId 标注必须撤下。");
        return sb.ToString();
    }
}
