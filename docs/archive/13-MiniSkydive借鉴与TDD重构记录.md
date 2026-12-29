# MiniSkydive 借鉴与 TDD 重构记录

日期：2026-12-25  
触发反馈：OurSky 在微软浏览器里做题仍误跑 Google Chrome；让画图时模型说“被隔开，做不了”。要求按 TDD 先红后绿，并参考 MiniSkydive 的实现方式。

## 1. 参考来源与提炼

参考开源项目：[MiG-NJU/MiniSkydive](https://github.com/MiG-NJU/MiniSkydive)（Apache-2.0，南京大学 MiG 组）。阅读其公开 README、Windows 指南及源码中的 `src/skydive_agent/actions/windows_executor.py`、`parser.py`、`agent/prompts.py`、`reflector.py`；参考克隆仅放在系统临时目录用于只读研究，完成后已删除，未把其代码或模型权重复制进 OurSky。

可迁移的设计：

1. **真实系统输入**：MiniSkydive Windows 执行器对 `drag` 使用 `SendInput`：按下左键后按绝对虚拟桌面坐标分多步移动，`finally` 中释放左键；这比窗口消息更适合 Chromium、画图等自绘/合成控件。
2. **快动作闭环，核验职责单一**：其提示强调一动作一步、用动作后的新画面确认；慢核验只检查目标是否真的完成，不代替规划器重新作答，也不把“模型觉得不理想”直接当用户任务失败。它还会回溯动作历史/失败策略。
3. **可校准坐标**：MiniSkydive 在动作后的画面画实际落点十字，便于下一步修正坐标；其 Windows 执行层还处理 Per-Monitor DPI、UIPI/UAC 权限带来的静默丢输入。
4. **工具能力扩展**：MiniSkydive 对复杂文件/日志/脚本任务支持升级到工具执行；OurSky 当前先补通用 GUI 基础，不把脚本执行硬塞进固定 GUI 步骤。

我们没有整体替换成 Python/实时全双工架构；本轮只把上述与当前故障直接相关的原则落到 OurSky 的 `DeepSeekComputerPlanner` / `ComputerTaskRunner` / `WindowsComputerDriver` / `MouseInjector`。

## 2. TDD：先失败的测试

在修改生产行为前新增/运行了以下回归测试。

### 2.1 三条核心失败

命令（定向运行 3 条）：

```text
BrowserInteractionUsesVisibleEdge_WhenOurSkyIsForegroundAndModelClaimsChrome
OccludedPaintWindow_IsRefocusedAndRetried_WithoutReplayingAnyAction
DragIsSupportedForPaintCanvas
```

修复前结果：**3 条全部失败**，不是无关错误：

- 浏览器：期望 `Microsoft Edge`，实际仍为 `Google Chrome`。旧逻辑只在系统前台本身就是浏览器时纠正；OurSky 浮窗为前台时看不到下面的 Edge。
- 遮挡恢复：模拟模型返回“画图窗口被其他窗口遮挡，画布被隔开，无法操作”，旧 `ComputerTaskRunner` 立即抛 `InvalidOperationException`，未调用 `PresentAsync` 恢复。
- 拖动画线：`ComputerPolicy.Validate` 抛 `无法安全执行「Drag」`，原模型动作集合根本没有拖动。

### 2.2 只读误判失败

真实联动 OurSky 置顶 + Edge 时，又发现指令 “…只做这一题，不要打开谷歌浏览器” 被旧 `ReadOnly` 的泛化 `不要` 命中，抛 `只读请求不可执行`。先新增 6 个 theory：

```text
ActionRequestWithNegatedWrongAppIsNotEmptyReadOnly
```

修复前：**2 条应执行的请求被错误判为只读**（“不要打开谷歌浏览器”“不要保存到文件”）；另外 4 条只读/执行边界正确。修复后 6 条全部符合预期。

## 3. 生产修复

### 3.1 场景级应用解析，模型不再决定浏览器品牌

- `DesktopController.VisibleApplicationPathsByZOrder()` 按 Z 序返回可见顶层窗口的实际可执行路径，跳过 OurSky 自身。
- `DeepSeekComputerPlanner.PlanAsync` 在有真实截图时同时发送：
  - Windows 前台进程/标题（可能仍是我们自己的 `OurSky.exe`）；
  - `visibleBrowsers`（按屏幕 Z 序识别到的实际可见浏览器）。
- `NormalizeForegroundBrowser` 对非启动类的浏览器交互步骤按优先级纠正：
  1. 用户指令中明确且**未被否定**的浏览器：“在微软浏览器/Edge…”→ Edge，“谷歌/Chrome…”→ Chrome，火狐/Firefox→Firefox；“不要打开谷歌”不会被当成选择 Chrome。
  2. 真正的前台浏览器。
  3. 截图所在桌面按 Z 序最靠前的可见浏览器。
- 只改 `Click/RightClick/DoubleClick/Scroll/Drag/TypeText/Hotkey` 的应用归属，不改变 `OpenApp/OpenUrl` 等显式启动目标；也不改变步骤文字、风险或载荷。
- 回归测试是纯函数：前台为 OurSky.exe、可见 Edge、模型给 Google Chrome、指令“在微软浏览器…不要打开谷歌”，结果必须是 Microsoft Edge。

### 3.2 遮挡不再直接失败，真正恢复窗口

- `ComputerTaskRunner` 当模型返回 `blocked` 且说明是**遮挡/挡住/隔开/不在前台/covered/obscured**等，并且当前步骤不是系统启动类时，走恢复而不是终止：调用真实 `driver.PresentAsync(step, allowLaunch:false)` 将目标窗口切回，等待后重新核验同一个**尚未派发**的步骤；最多 3 次，不重放任何已派发动作。
- `DesktopController.ActivateWindow` 使用 `ShowWindowAsync` + `AttachThreadInput`（前台线程/目标线程）+ `BringWindowToTop` + `SetForegroundWindow`，比单独 SetForegroundWindow 更稳；`WindowsComputerDriver.PresentAsync` 与派发前后台检查都使用它，并做一次重试与状态追踪。
- 不是所有 blocked 都硬恢复：只有“目标被遮挡/焦点不对”等明确可恢复类别；目标不存在、歧义、权限/验证码仍停止并报告。

### 3.3 画图拖动：补 Drag + 真实 SendInput 绝对轨迹

- 动作协议新增 `Drag`，`ComputerDecision` 增加 `endX/endY`；规划提示允许在画图等可见白色画布上拖动画线，Grounding 必须给起点 `x/y` 与终点 `endX/endY`（0..1000）。
- Driver 校验起点、终点均落在同一真实目标窗口内；目标窗口外或缺少终点回到重新定位，不盲拖出窗口。
- `MouseInjector.Drag`：定位起点、左键按下、按 20 个插值点以 `MOUSEEVENTF_MOVE | ABSOLUTE | VIRTUALDESK` 注入真实轨迹（参考 MiniSkydive Windows drag 模式），约 12 ms/步，最后在 `finally` 释放左键；所有事件带 `OURS` 标记。
- `DesktopInputGuard` 在注入期间忽略自身原始鼠标输入，避免把机器人画线当作“用户接管”；真实用户动鼠标仍暂停。

### 3.4 只读分类收紧

旧列表里的泛化“不要/别点/别动”删除，改成明确的只读或不动手短语（“只讲解/只指出/只预览/只规划/不要执行/不要操作/别点击/不要动手…”）。“不要打开谷歌”“不要保存到文件”“别用浏览器”只是对特定副作用的限制，不再把整条任务判成只读。

## 4. 修复后的验证

### 4.1 自动测试

- 定向 9 条相关回归：**9 通过，0 失败**。
- 全量：`dotnet test OurSky.sln -c Debug`：**203 项通过，0 失败，0 跳过**；构建 **0 警告、0 错误**。

### 4.2 真实画图画线

真实模型 `deepseek-flash` + 真实 WGC + 真实 PaintApp，指令「打开系统自带的画图软件，在画布上画一条明显的直线，然后停在画图窗口。」

- 模型规划 `OpenApp 画图 → Drag 画布`；
- Grounding 多次给出拖动的起点/终点，前两次因落在有效画布范围外被本地校验退回（步骤没有派发、没有乱画），第三次起止点在画布内；
- `MouseInjector.Drag` 真实按住并移动指针，画布出现黑色直线；最终模型核验“画布上可见一条从左上到右下的明显黑色直线”，返回 done；
- 探针退出码 **0**，测试启动的画图进程已关闭。

这验证了实际画线，不只是“打开画图窗口”。

### 4.3 真实 Edge：OurSky 置顶时仍选 Microsoft Edge 并答对

为直接覆盖用户反馈条件：启动隔离的真实可见 Edge（临时 profile、独立进程）打开 Runoob Python 测验，再把真实 `OurSky.exe` 启动并保持 Topmost 浮在最上方（WGC 自排除 OurSky），探针用同一生产规划/执行组件运行。指令：

> 在微软浏览器里面做当前这道 Python 测验题：选择正确答案，然后点击「下一题」。只做这一题，不要打开谷歌浏览器。

实际结果：

- 首轮无图返回 `observe`，系统采集真实主屏后重规划；
- 模型输出 `app=Microsoft Edge`，正确选 `C. print`；
- 先关闭 Edge 同步提示，再真实指针点击 `print`，Grounding 核验选项 **绿色选中并带勾选**，页面显示「解析：回答正确」；
- 点击「下一题」，最终显示新题目（第 2 题）并 done；
- 探针退出码 **0**；测试启动的 OurSky 和隔离 Edge 均结束，临时 profile 删除，未操作原有用户 Edge 标签。

## 5. 尚未覆盖

- 真实只读/遮挡恢复路径已由确定性单测锁定，真实画图任务中窗口已在前台未强制制造遮挡；真实物理遮挡矩阵仍需后续补测。
- 真实端到端只做了画图一条线和单题作答；没有连续完成整张 30 题测验，也没有测试保存文件、复杂形状、图层、验证码或登录。
- MiniSkydive 的连续屏幕历史、动作后落点十字、慢思考独立核验/工具升级是后续方向；本次未复制其整套实时音频/记忆系统。
