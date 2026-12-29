using OurSky.Capture;

namespace OurSky.Automation.Execution;

internal sealed record ComputerStep(string Kind, string App, string Target, string? Value, bool? Sensitive, string Expected)
{
    public bool UsesPoint => Kind is "Click" or "RightClick" or "DoubleClick" or "Scroll" or "Drag";
    public bool OpensTarget => Kind is "OpenApp" or "OpenUrl" or "SearchWeb" or "OpenFolder";
    public string Description => $"{App} · {Kind switch {
        "OpenApp" => "打开或切换", "OpenUrl" => "访问网址", "Click" => "点击", "RightClick" => "右键",
        "DoubleClick" => "双击", "Drag" => "按住拖动", "TypeText" => "输入", "Hotkey" => "按键", "Scroll" => "滚动",
        "SearchWeb" => "网页搜索", "OpenFolder" => "打开文件夹", _ => Kind
    }} {Target}" + (string.IsNullOrEmpty(Value) ? "" : $"「{Value}」");
}

internal static class ComputerPolicy
{
    public static void Validate(ComputerStep[]? steps)
    {
        if (steps is not { Length: > 0 }) throw new InvalidOperationException("任务步骤不完整，请重新规划。");
        foreach (var step in steps)
        {
            if (step is null || string.IsNullOrWhiteSpace(step.Target) || string.IsNullOrWhiteSpace(step.App)
                || string.IsNullOrWhiteSpace(step.Expected) || step.Sensitive == null || step.App.Length > 120
                || step.Target.Length > 300 || step.Expected.Length > 400 || step.Value?.Length > 4096)
                throw new InvalidOperationException("步骤缺少目标、预期结果或风险信息。");
            var valid = step.Kind switch
            {
                "OpenApp" or "Click" or "DoubleClick" or "RightClick" or "Drag" => string.IsNullOrEmpty(step.Value),
                "TypeText" => !string.IsNullOrWhiteSpace(step.Value) && !step.Value.Any(char.IsControl),
                "Hotkey" => step.Value is not null && WindowsKeys.Parse(step.Value) != null,
                "Scroll" => int.TryParse(step.Value, out var n) && n is >= -12 and <= 12 and not 0,
                "OpenUrl" => BrowserNavigation.SafeWebUri(step.Value, out _),
                "OpenFolder" => !string.IsNullOrWhiteSpace(step.Value) && step.Value.Length <= 1024,
                "SearchWeb" => !string.IsNullOrWhiteSpace(step.Value) && step.Value.Length <= 512 && !step.Value.Any(char.IsControl),
                _ => false
            };
            if (!valid) throw new InvalidOperationException($"无法安全执行「{step.Kind}」，请换一种操作方式。");
        }
    }

    // 点击/输入这些控件会直接提交或改变外部状态；在目标或实际控件名称中出现就必须确认。
    private static readonly string[] CriticalTargets =
    [
        "发出","发送","发表","发布","转发","提交","确认","确定","同意","允许","授权","共享","分享","上传","保存","保存为","另存为",
        "支付","购买","下单","付款","转账","安装","删除","清空","移除","覆盖","替换","丢弃","永久","退出","注销",
        "send","submit","delete","remove","discard","post","confirm","ok","yes","pay","purchase","upload","share","publish","replace","allow","authorize","install","save"
    ];

    public static bool NeedsConfirmation(ComputerStep step, string localName)
    {
        if (step.Sensitive != false) return true;
        // 只把“真实控件名”或短按钮标签当作动作身份。自然语言的长区域描述（如“画布中覆盖整条线的矩形区域”）
        // 中的“覆盖”只是几何关系，不能当成覆盖文件；否则会误拦正常重规划。
        // 真实 UIA 控件名 localName 始终参与风险判断，模型明确 sensitive=true 也始终确认。
        if (HasActiveCriticalAction(localName, CriticalTargets)) return true;
        var target = step.Target.Trim();
        var quote = target.IndexOf('「');
        var end = quote < 0 ? -1 : target.IndexOf('」', quote + 1);
        var isExplicitLabel = end > quote;
        var compactLabel = isExplicitLabel ? target[(quote + 1)..end].Trim() : target;
        if ((isExplicitLabel || compactLabel.Length <= 12) && HasActiveCriticalAction(compactLabel, CriticalTargets)) return true;
        if (step.Kind == "Hotkey")
        {
            var keys = step.Value!.Replace(" ", "").ToUpperInvariant().Split('+');
            return keys.Any(key => key is "ENTER" or "RETURN" or "DELETE" or "DEL" or "BACKSPACE" or "SPACE"
                or "S" or "V" or "X" or "W" or "F4" or "Y" or "Z");
        }
        // 完全权限下，不再因为自绘控件/网页文字没有可访问名称就反复弹确认；
        // 此时以模型明确风险标记和本地强副作用规则为准，未知目标仍受绑定坐标、前台与画面核验约束。
        return false;
    }

    // 预期说明常写“不覆盖旧文档”“不会发送”“请勿删除”。否定的是该后果时，不能让关键词反向升级成敏感操作。
    private static bool HasActiveCriticalAction(string action, string[] words)
    {
        foreach (var word in words)
        {
            var search = 0;
            while (search < action.Length)
            {
                var index = action.IndexOf(word, search, StringComparison.OrdinalIgnoreCase);
                if (index < 0) break;
                var prefix = action[..index].TrimEnd();
                var negated = System.Text.RegularExpressions.Regex.IsMatch(prefix,
                    @"(?:不要|不能|不得|不会|不必|不需|不需要|无需|避免|禁止|不准|不许|不再|不|别|勿|未|免)(?:被|进行|再次|重新|再|点击|单击|点|按|按下)?$",
                    System.Text.RegularExpressions.RegexOptions.CultureInvariant);
                if (!negated) return true;
                search = index + word.Length;
            }
        }
        return false;
    }

    /// <summary>
    /// 去掉模型为满足“然后停在那里/保持打开”而追加的末尾无效点击（标题栏、空白装饰区）。
    /// 只移除同时命中“被动区域 + 保持/不关闭/不修改”语义的末尾 Click，至少保留一步，绝不改动实际任务步骤。
    /// </summary>
    public static ComputerStep[] TrimTrailingPassiveSteps(ComputerStep[] steps)
    {
        var result = steps.ToList();
        while (result.Count > 1 && IsTrailingPassiveClick(result[^1])) result.RemoveAt(result.Count - 1);
        return result.ToArray();
    }

    private static bool IsTrailingPassiveClick(ComputerStep step)
    {
        if (step.Kind != "Click") return false;
        var passiveArea = new[] { "标题栏", "空白处", "空白区域", "空白区", "装饰区", "非操作区" };
        var passivePurpose = new[] { "停留", "保持打开", "保持在前台", "保持前台", "不关闭", "不保存", "不修改", "不执行", "焦点回到" };
        if (passiveArea.Any(area => step.Target.Contains(area, StringComparison.Ordinal))
            && passivePurpose.Any(purpose => step.Expected.Contains(purpose, StringComparison.Ordinal)))
            return true;

        // 模型有时把“读取结果/确认成功提示”误写成对状态文字的 Click。状态文字不是要点击的控件，完成后应直接 done。
        var informationTarget = new[]
        {
            "成功提示", "状态提示", "结果提示", "提示信息", "页面提示", "成功消息", "结果文本",
            "显示区结果", "结果区", "结果栏", "状态栏", "提示文本", "状态文字", "结果文字"
        };
        var observationPurpose = new[]
        {
            "确认", "核验", "核对", "读取", "查看", "看到", "仅观察", "仅确认", "仅核对", "停留", "停在", "告知用户"
        };
        var hasSideEffect = new[] { "打开", "提交", "发送", "删除", "付款", "支付", "保存", "切换", "导航", "下载", "安装", "选择文件" };
        return informationTarget.Any(info => step.Target.Contains(info, StringComparison.Ordinal))
            && observationPurpose.Any(purpose => step.Expected.Contains(purpose, StringComparison.Ordinal))
            && !hasSideEffect.Any(action => step.Expected.Contains(action, StringComparison.Ordinal));
    }

    // 只读必须是“只解释/只规划/明确不要动手”的整句意图。
    // 不能看到“不要打开谷歌/不要保存”这种对某个副作用的否定就把整个执行任务判成只读。
    public static bool ReadOnly(string input) =>
        new[] { "只讲", "只看", "只标", "只指出", "只读", "只告诉", "只预览", "只规划", "给出步骤", "给出操作步骤",
            "不要执行", "不执行", "不要操作", "不用操作", "不要动手", "先不要动手", "不要点击", "别点击", "别操作", "不要动鼠标",
            "如何", "怎么", "为什么", "是什么", "哪里", "在哪", "能否解释", "解释一下",
            "屏幕上有什么", "桌面上有什么", "帮我看看", "有什么内容" }
        .Any(x => input.Contains(x, StringComparison.OrdinalIgnoreCase));
}
