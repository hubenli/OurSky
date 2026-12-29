# AGENTS.md — 项目交接与协作约定

> 面向继续本项目的 AI 代理。
> 顶层依据：[`docs/00-项目总纲.md`](docs/00-项目总纲.md)（§10.1.2 开关默认、§10.1.3 受限项、§10.1.4 测试稳定性）；文档索引：[`docs/README.md`](docs/README.md)；历史归档在 `docs/archive/`（只读，不再更新）。
> 本文件只写**长期有效的约定**与**如何就地核实环境**；会过期的数字（测试总数、进程数、密钥状态、设备清单）不写死，现场取数。

## 1. 环境（先自检，别照抄旧快照）

仓库是嵌套的：工作区根 `<workspace>\oursky-main`，**仓库根** `<workspace>\oursky-main\oursky-main`
（本机 `<workspace>` = `D:\DeepSeek\Workshop\workspase01`）。工作区根的 `tmp/` 放临时产物。

```powershell
# 30 秒环境自检（只读，不打印密钥值）
$repo = 'D:\DeepSeek\Workshop\workspase01\oursky-main\oursky-main'
"git repo      : $(Test-Path "$repo\.git")"
"git remote    : $(git -C $repo remote -v 2>$null)"
"vision key env: $([bool]$env:OURSKY_VISION_API_KEY)   agent key env: $([bool]$env:OURSKY_AGENT_API_KEY)   bridge json: $(Test-Path "$env:USERPROFILE\.oursky\agent-bridge.json")"
Add-Type -AssemblyName System.Windows.Forms; [System.Windows.Forms.Screen]::AllScreens | ForEach-Object { "screen $($_.DeviceName) primary=$($_.Primary) $($_.Bounds)" }
"dotnet        : $(dotnet --version)"
"edge procs    : $((Get-Process msedge -ErrorAction SilentlyContinue | Measure-Object).Count)"
```

**快照（2026-12-28 实测，会变，以自检为准）**

| 项 | 实测值 | 备注 |
|---|---|---|
| 系统 | Windows 11 家庭中文版 10.0.22631 x64（Redmi Book Pro 15 2022） | 无 Hyper-V，未装 VM 软件；不是 Win10 |
| 屏幕 | 单屏 3200×2000 物理 / 1600×1000 DIP（DPI 192 = 200%） | 多屏验收做不了，如实标「未测（单屏）」 |
| 声音 | Realtek + Intel 智音（内置阵列，拾音弱 −64~−70 dB） | 外接耳麦以当时设备为准；本地中文识别实测不可用 |
| 工具链 | dotnet 10.0.403；`build.cmd` 存在；git 2.56（user=hubenli）；无 `gh` | — |
| 密钥 | 两个 env 与 `~/.oursky/agent-bridge.json` **均无** | 无 key 跑不了真实模型；脚本模型结果必须写「未用真实模型」 |
| 版本控制 | 仓库**无 `.git`**，无远端 | 见 §6 D-3 |
| 网络 | github.com:443 可达 | 远端 CI 可行（需先建仓 push） |

## 2. 构建 / 测试（默认做法，可按影响范围裁剪）

```powershell
cd D:\DeepSeek\Workshop\workspase01\oursky-main\oursky-main
dotnet build OurSky.sln -c Debug --nologo -v minimal           # 期望 0 警告 0 错误
dotnet test  OurSky.sln -c Debug --no-build --nologo -v minimal
# 只跑相关：--filter "FullyQualifiedName~XxxTests"
# 验收/CI 才建议加：--logger "trx;LogFileName=x.trx" --blame-hang-timeout 20s
```

- 先测后改：新行为先写会失败的测试，再实现。
- **按影响范围验证**：只改文档不跑真机桌面步骤；没改代码不重跑真机矩阵；改代码至少跑受影响测试，验收时跑全量。
- 手工临时产物放工作区根 `tmp/`（或 `.gitignore` 已忽略处）；dotnet/testhost 自己的系统临时文件不受此限。
- 收尾：只更新当前有效文档——`docs/00`（约束/架构/开关变化时）、`docs/04`（能力/验证状态）、`docs/05`（开发方法/踩坑），必要时 README 与本文件；**不要再按轮次追加长流水账**，历史放 `docs/archive/`。
- `git commit / push` 默认不做，除非用户明确要求。
- `dtodo` 等宿主工具按当前环境有无使用，不是项目依赖。

## 3. 必须遵守（用户已拍板 / 项目不变量）

1. **LICENSE / 著作权人 / CI 已定**：Apache-2.0、著作权人 **利宇**、GitHub Actions（`.github/workflows/ci.yml`，`Publish-Release` 暂不接）。改动需用户确认；`EngineeringBaselineTests` 有正向断言。
2. **默认行为变更须用户确认；新开关默认关闭**。`OURSKY_AGENT_MODE=full` 是档位不是开关；`OURSKY_VOICE_STREAMING` 是唯一例外（未设置且云端 ASR 可用时自动启用，本地仍默认关，显式 `0/false` 关）。开关清单以 `docs/00` §10.1.2 为准。
3. **S4-B 仍是「进行中」**：入口 `tools/Run-RealMatrix.ps1` + 模板 `docs/19-真机矩阵记录.md`。涉及真实模型 / 真实桌面 / 麦克风 / 多屏的结论，必须如实写环境限制，**不得把脚本模型当成真实模型**。
4. **语音能力不当作「已验收可用」**：本地中文识别（`MS-2052-80-DESK`）实测不可用；不得升级为已验收。
5. **public 类型/公开成员的删除必须先列入 `docs/22-待用户决定清单.md` 等用户确认**；只有 `internal`/`private` 且全仓零引用（须核对 `src/`、`tests/`、`tools/` 及反射、DI、XAML/JSON、文档、序列化名）才可免确认清理。
6. **隐私规则须启动前经环境变量给定**（`AgentPrivacyPolicy.Active` 进程级固定）；三处消费方（遮罩 / 列表过滤 / 输入拒绝）必须同源。
7. **`docs/07-平台能力清单-本机.md` 哈希固定**：SHA-256 `ED040CB6DB91166A956174B7148BFFB0807C30154069631D74ED14ED34A4CA02`，测试不得改写（`PlatformCapabilityProbeTests` 写临时目录）。
8. **不要改真实安装目录的 ACL**（历史事故：曾影响 19,848 个对象，已回滚）；实验一律在工作区 `tmp/` 的运行时副本上做。
9. **批次不得擅标「已修复」**：必须测试通过 + 文档同步（`docs/04` 能力/验证状态、必要的 `docs/00`/`docs/05`）。

> 除以上 9 条外，本文其余内容都是**默认做法**，可依环境与任务调整；不要把它们当铁律。

## 4. 测试稳定性（新增真机 / 进程测试必看）

已定位的偶发根因（证据见 `docs/00` §10.1.4），改测试前先对照：
1. **WGC 并发挂起** → 放 `[Collection("RealScreenCapture")]`；`CaptureOneAsync` 超时覆盖 `StartAsync`。
2. **环境变量并行竞争** → 改 env 的测试类放 `[Collection("EnvironmentVariables")]` 串行。
3. **正则 100ms 超时** → `DesktopCommandParser` 超时 100→2000ms，`ParseDetailed` 显式降级 `TimedOut`。
4. **Edge 并行启动** → 浏览器/脚本沙箱测试放 `[Collection("RealDesktopApps")]`；NavigateTimeout 12→20s、端口等待 15→25s。
5. **浏览器 socket 无超时** → `SendAsync`/`EnsureStartedAsync` 套 `CommandTimeout`（默认 30s，超时 `browser_timeout`）。`--blame-hang-timeout 20s` 早于工具默认 60s，所以工具自身必须有界超时，不能只靠调度器。

新增真机/进程测试：放进对应 Collection（禁用并行），并带 `--blame-hang-timeout` 跑。
测试里遇到 `msedge` 等进程：**不要杀非本次启动的进程**（可能用户正在用）；也不要用进程数量判断是否有测试残留。

## 5. 代码地图（S/P 批次落点）

| 能力 | 文件 |
| --- | --- |
| 性能/卡死与坐标帧 | `ToolScheduler.ExecuteAsync`（硬截止 `Unknown/tool_timeout`）、`GuiCoordinateFrame` + `WindowsGuiBackend.TryPoint/PointRisk` + `ScreenTool` 观察帧传递、`WindowsComputerDriver.InspectHitAsync`（800ms UIA 命中核验）、`AgentLoop` 连续纯观察/重复成功动作纠偏、`PaintStrokeTool`/`MouseInjector` 去重、`ModelProfilesStore.PersistMigratedFile` |
| 变化帧历史 S1-A | `src/Capture/FrameHistory.cs`、`WgcScreenCaptureService.History` |
| 执行中改口 S1-C | `src/Agent/AgentRevisionPolicy.cs`（含 `AgentSteering`） |
| 快慢双决策 S1-B | `src/Agent/AgentDecider.cs`（`OURSKY_AGENT_DECIDER=off\|heuristic\|openai:<model>`，默认 off） |
| 逐条派发 S1-D | `src/Agent/AgentDispatchPolicy.cs`（`OURSKY_AGENT_SEQUENTIAL_DISPATCH`，默认 off） |
| 虚拟指针 S1-E | `src/Agent/AgentPointerHints.cs`、`AgentPointerFeedback.cs`、`AnnotationOverlayWindow.ShowPointerHint`（默认 off） |
| 准流式语音 S2-A | `src/Speech/StreamingTranscriber.cs`、`LiveVoice.Partial`、`OURSKY_VOICE_STREAMING`（云端可用时自动；本地默认关） |
| 语音识别后处理 | `src/Speech/TranscriptNormalizer.cs`、`VoiceSegmenter`、`LiveVoice.LooksLikeEcho` |
| 打断细化 S2-B | `src/Agent/AgentInterruptPolicy.cs`（None/BargeIn/Revision/Stop/NewTask） |
| 三模式 S2-C | `src/Agent/AgentPermissions.cs`（`AgentInteractionMode`、`OURSKY_AGENT_MODE=full\|ask\|guide`） |
| 时间线记忆 S3-A | `src/Vision/TimelineMemory.cs` + `src/Agent/TimelineTools.cs`（`OURSKY_AGENT_TIMELINE_TOOL` 默认 off） |
| 逐应用隐私 S3-B | `src/Capture/AgentPrivacyRules.cs`（`AgentPrivacyPolicy.Active` 唯一来源；`WindowMasker`、`PrivacyWindowScanner`、`OURSKY_AGENT_PRIVACY`） |
| 任务绑定/切屏 P2-B5 | `src/Agent/TaskBinding.cs`、`MainWindow.Agent/Companion` |
| 浏览器事件缓冲 P1-B3 | `src/Agent/BoundedEventBuffer.cs`、`BrowserTools.cs` |
| 离线基准 S4-A | `src/Agent/OfflineBenchmark.cs`（13 场景，`SchemaVersion=1`）、`tools/OurSky.Bench`（含 `--drawing`） |
| 手绘基准 P2-B6 | `src/Agent/DrawingBenchmark.cs`、`tools/OurSky.DrawProbe` |
| 打包 S4-C | `tools/Publish-Release.ps1`（`-SelfContained`、`BUILD-INFO.json` 标注未签名）、`docs/20` |
| 真机矩阵 S4-B | `tools/Run-RealMatrix.ps1`、`docs/19`；探针：`OurSky.S1Probe`、`OurSky.MicProbe`、`OurSky.PrivacyProbe`、`OurSky.DrawProbe` |
| 语音不可用提示 | `src/Speech/WindowsVoice.RecognizeDetailed`、`LocalAsrAvailability`、`MainWindow.OnLocalAsrUnavailable` |
| U-1 便签/标注淡出 | `AnnotationModels.cs`（`AnnotationShape.Note`）、`AnnotationOverlayWindow.AddNote`/`StartFadeIfConfigured`、`AnnotationFadePolicy.cs`（`OURSKY_ANNOTATION_FADE_MS` 默认空） |
| 会话用量 C-2 | `src/Agent/SessionUsage.cs`（`OURSKY_AGENT_USAGE_BUDGET_TOKENS` 默认 0、`OURSKY_AGENT_USAGE_PAUSE_PERCENT` 默认 50）、`AgentLoop.usageGate`、`MainWindow.UsageText` |
| 速度档位 C-1 | `src/Agent/AgentSpeedPolicy.cs`（`OURSKY_AGENT_ACTION_SPEED` / `OURSKY_AGENT_MODEL_SPEED`）、`WindowFocusRetrier`、`AgentRuntimeService` |
| 微调细节与脚本 | `MouseSpeedPolicy.cs`（`OURSKY_MOUSE_SPEED`）、`CaptionSettingsStore.cs`、`PointerHintMotion.cs`、`tools/ProbeTools.ps1`、`tools/Run-VoiceRealTest.ps1` |
| 共享工具（P2-B2 抽出） | `src/Automation/Execution/ComputerCommon.cs`（`ComputerStep`、`ComputerPolicy`；v2 也在用） |
| 受控演示（P2-B2 隔离） | `tools/OurSky.ControlledDemo/` |
| 边听边做 | `src/Agent/AgentExecutionGate.cs`、`src/Desktop/VoiceIntentRouter.cs`、`docs/archive/23-边听边做设计.md`、`docs/archive/26-语音识别与意图优化改动书.md` |
| 多模型配置 | `src/Configuration/ModelProfiles.cs`（`%LOCALAPPDATA%\OurSky\model-profiles.json`，`OURSKY_MODEL_PROFILES_PATH` 可覆盖）、`SettingsWindow` |

## 6. 未完成 / 待拍板（2026-12-28）

- **D-3 `git init`**：未做（无 `.git`）。做 P2-B2-3 删除前应先建基线。
- **P2-B2-3 旧 v1 链删除**：旧链已标 `[Obsolete]`、受控演示已隔离到 `tools/OurSky.ControlledDemo`；但 `GuiTools.cs` / `PaintStrokeTool.cs` 仍调 `WindowsComputerDriver.InspectHit/GetFocus/LastContext/InspectFocus`，`DesktopTools.cs` 仍调 `DeepSeekComputerPlanner.EncodeScene`，`MainWindow.xaml.cs` / `ServiceRegistration.cs` 仍注册旧服务，测试仍有引用 → 需先抽公共 helper 再删。
- **P2-B3 能力分级默认档位**：当前默认 `full`（`OURSKY_AGENT_PERMISSION_MODE=capability` 才启用清单）。
- **P2-B1**：已拍板维持现状（语言内守卫 + Job Object），见 ADR-001。
- **P2-B4**：已拍板选 A（不引入 CDP 库），见 ADR-003。
- **P2-B8** Win10 22H2：本机无环境；GitHub Actions 的 windows-latest 也不是 Win10。
- **P1-B14** 效率复测：需真实模型。
- **S4-B** 真机矩阵：需真实模型密钥 + 多屏环境。
- **V-1** 真人语音复测：`tools/Run-VoiceRealTest.ps1` + `docs/24`，需真人配合。

## 7. 已完成（按能力归类，不写轮次流水）

- **S 系列**：S1-A/B/C/D/E、S2-A/B/C、S3-A/B、S4-A（13 场景离线基准）、S4-C（打包）、S3-C（LICENSE/CI）已完成；**S4-B 进行中**。
- **性能诊断后的优化**：`ModelProfilesStore` v1→v2 迁移落盘；`ToolScheduler` 硬截止 `Unknown/tool_timeout`；`GuiCoordinateFrame` 统一坐标帧 + `InspectHitAsync` 800ms；`AgentLoop` 纯观察/重复动作纠偏；`mouse_strokes` 去重与单步插值。
- **日志复盘防卡死**：按工具名累计连续失败（`MaxConsecutiveToolFailures=3`）停止；第 20/40 轮自检提醒；`ScriptUsePolicy` 增桌面控制关键词；审计保留短 `errorCode`。
- **抓屏可靠性**：新增 `src/Capture/GdiScreenCapture.cs`（GDI 兜底 + 隐私涂黑）；WGC→GDI 自动切换；`CaptureOneAsync` 单一总超时；`ScreenTool` 复用最新帧、失败带 `screen_capture_failed:<原因>`。
- **原生工具三态**：`SettingsWindow.NativeToolsBox` 三态；`ModelProfilesStore.CurrentDefaultsVersion=2`（旧 `false` 自动迁回 `null`）。
- **完全权限自动放行**（2026-12-28 用户要求）：`Full` 模式下关键步骤直接执行不再确认；`ask` 仍每步确认，`guide` 仍只读/只标注（`AgentModeTests` 19 项）。
- **长条浮窗置顶/可拖动**（用户要求）：`MainWindow*.cs` 不得再出现 `Topmost = false`；`LiveBar` 可拖动；`EngineeringBaselineTests.FloatingBar_IsAlwaysTopmost_AndDraggable` 守护。
- **API key / 云端语音设置解耦**：`VisionAccess.ApplySettings` 不因语音密钥缺失回滚主密钥；仅内存 `_sessionSpeechKey`；优先级「单独语音密钥 → 语音环境变量 → 同地址主密钥」。
- **多模型配置**：`ModelProfilesStore` + `SettingsWindow` 下拉/新建/保存/删除；内置「Deep seek官方」（api.deepseek.com / deepseek-flash / 4096 / 非思考 / NativeTools 自动）。
- **语音识别与意图优化**：`TranscriptNormalizer`、云端 ASR 参数、VAD 双阈值 + 400ms 收尾、回声 Dice、`SteerQuestion`/`Ambiguous`、云端可用时准流式自动启用。**未验证**：真人声 / 云端 ASR 密钥 / 真实模型 / 真机延迟。
- **速度与用量（C-1 / C-2）**：`AgentSpeedPolicy`、`SessionUsage`/`AgentUsagePolicy`、`AgentLoop.usageGate`、`MainWindow.UsageText`/`ApproveAsync`；默认行为不变。
- **工程与脚本**：U-2 探针脚本参数化、干净重建验证、U-3 文档收敛、窗口标题首字符修复、`Run-RealMatrix.ps1` 汇总自校验、`Run-VoiceRealTest.ps1`、`docs/24`、`docs/27`。
- **文档收敛（2026-12-28）**：活跃文档精简为 `docs/README.md` 列出的核心/专题；18 份历史文档移入 `docs/archive/`；`docs/00/04/05` 重写为当前有效内容（不再堆轮次流水账）；`docs/07` 未改。
- **语音结论**：本地中文识别（`MS-2052-80-DESK`）**不可用**（TTS 5 句仅 1 句正确、置信度与正确性无关）；需云端 ASR 或换引擎。

## 8. 本文件变更记录

- 2026-12-28：优化 AGENTS.md —— 环境信息改为「先自检 + 快照可过期」，不再把进程数/耳麦型号/密钥状态写死成规则；硬约束收敛为 §3 的 9 条用户拍板/项目不变量，其余降为「默认做法、可按影响范围裁剪」；移除宿主专有工具依赖；保留测试稳定性根因与代码地图，并更新离线基准（13 场景/SchemaVersion=1）与未完成清单（D-3、P2-B2-3、P2-B3、P2-B8、S4-B、V-1、P1-B14）。
