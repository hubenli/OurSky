# 对标 Skydive 生态：差距分析与达标路线

- 更新：2026-12-27（Asia/Shanghai）
- 状态：研究结论与实施基线（用户 2026-12-26 提出「研究同类型项目 skydive，达到这种程度后再微调细节」；2026-12-27 按要求补齐每条结论的原始链接与抓取日期、重抓此前超时的源码、核实官方归属并单列未核实项）
- 关联：[`docs/00-项目总纲.md`](00-项目总纲.md) 第 5 节能力矩阵、第 12 节风险；[`docs/14-下一阶段目标-可靠完成复杂长任务.md`](14-下一阶段目标-可靠完成复杂长任务.md)

## 0. 证据规则（本文件自述）

- 每条对标结论都带证据编号，编号对应第 1 节来源表（含原始 URL 与抓取日期）。正文不写没有编号的行业结论。
- 证据等级：
  - **A｜官方一手**：厂商官方公告/帮助中心，只能证明「可观察行为」，不能证明内部实现。
  - **B｜源码**：仓库中可直接读取的实现文件（给出文件路径与 blob/内容摘要）。
  - **C｜项目自述**：README/项目文档，未经独立复跑。
  - **D｜二次媒体**：只用于发现线索，**不进入结论**。
- **未核实项集中放在 1.3**，不参与第 2、3 节结论，也不作为 S1–S4 路线依据。
- 抓取日期统一为 2026-12-27（Asia/Shanghai）；2026-12-26 已抓到的材料在备注里注明。

## 1. 来源、归属与抓取结果

| 编号 | 项目 | 归属核实 | 等级 | 原始链接 | 抓取日期与结果 |
| --- | --- | --- | --- | --- | --- |
| S1 | **OpenAI Skydive 帮助中心** | **属实**：OpenAI Support 域名、面包屑 ChatGPT › Desktop app (Mac and Windows)，正文写明使用 ChatGPT 桌面应用 | A | [Using Skydive on Mac and Windows](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows) | 2026-12-27 HTTP 200，正文完整读取 |
| S2 | **OpenAI Skydive 官方公告** | 属实：[openai.com](https://openai.com/index/meet-skydive/) 官方页面（[中文版](https://openai.com/zh-Hans-CN/index/meet-skydive/)） | A（仅行为） | [meet-skydive](https://openai.com/index/meet-skydive/) | 2026-12-27 直接抓取偶发 DNS ENOTFOUND，搜索摘要可见官方正文；行为结论以 S1 为准 |
| S3 | **MiG-NJU/MiniSkydive README** | Apache-2.0，南京大学 MiG 组 | C | [README](https://github.com/MiG-NJU/MiniSkydive/blob/main/README.md) | 2026-12-26 HTTP 200 已读；2026-12-27 重抓 raw 超时，内容以 12-26 版为准 |
| S4 | **MiniSkydive 仓库树** | 同上 | B（结构） | [git trees/main](https://api.github.com/repos/MiG-NJU/MiniSkydive/git/trees/main?recursive=1) | 2026-12-26 HTTP 200 |
| S5 | **MiniSkydive `agent/reflector.py`** | 同上 | B | [raw](https://raw.githubusercontent.com/MiG-NJU/MiniSkydive/main/src/skydive_agent/agent/reflector.py) | 2026-12-27 **重试成功 HTTP 200**（前次超时）；见 1.2 |
| S6 | **MiniSkydive `context/memory.py`** | 同上 | B | [blob](https://github.com/MiG-NJU/MiniSkydive/blob/main/src/skydive_agent/context/memory.py)｜[API](https://api.github.com/repos/MiG-NJU/MiniSkydive/contents/src/skydive_agent/context/memory.py) | 2026-12-27 raw 仍超时/ECONNRESET，改走 GitHub Contents API **HTTP 200**（21,470 字节，sha `a438269c7d79cb6b40515d9f57d8b30e03cc1f44`），已解码核对；见 1.2 |
| S7 | **MiniSkydive Skydive-Arena** | 同上 | C | [skydive-arena/README](https://github.com/MiG-NJU/MiniSkydive/blob/main/skydive-arena/README.md) | 2026-12-26 HTTP 200 |
| S8 | **Valen-Team/open-skydive README** | Apache-2.0，Valen 团队 | C | [README](https://github.com/Valen-Team/open-skydive/blob/main/README.md) | 2026-12-26 HTTP 200 |
| S9 | **Open Skydive `docs/observations.md`** | 同上 | C（自述，非第三方复核） | [blob](https://github.com/Valen-Team/open-skydive/blob/main/docs/observations.md)｜[API](https://api.github.com/repos/Valen-Team/open-skydive/contents/docs/observations.md) | 2026-12-27 raw 超时，Contents API **HTTP 200**（4,565 字节，sha `ac7a8ce96eee72e7f1f4d49f27eb135ce2aef190`）；见 1.2 |
| S10 | **Open Skydive `docs/performance.md`** | 同上 | C | [blob](https://github.com/Valen-Team/open-skydive/blob/main/docs/performance.md)｜[API](https://api.github.com/repos/Valen-Team/open-skydive/contents/docs/performance.md) | 2026-12-27 raw 超时，Contents API **HTTP 200**（65,517 字节，sha `05feef024ae4c1c99b326fb8d3bab107720f2cb3`）；见 1.2 |
| S11 | **walidboulanouar/freefall README** | MIT，社区项目 | C | [README](https://github.com/walidboulanouar/freefall/blob/main/README.md) | 2026-12-26 HTTP 200 |
| S12 | **awesome-skydive-agents** | 社区索引 | C（仅导航） | [README](https://github.com/RealtimeAgents/awesome-skydive-agents/blob/main/README.md) | 2026-12-26 HTTP 200；仅用于发现项目，不引用其统计数字作结论 |

### 1.1 归属核实：「官方 OpenAI Skydive」属实

- [S1] 是 OpenAI 帮助中心文章，标题「Using Skydive on Mac and Windows」，隶属 ChatGPT › Desktop app (Mac and Windows)，正文写明「Use the ChatGPT desktop app for Mac or Windows」「Skydive can guide you through a task in an app on your computer or carry it out for you」。
- [S2] 为 openai.com 官方公告页（`/index/meet-skydive/`，2026-12-14 发布；2026-12-18 更新为已接入 Windows 版 ChatGPT 桌面应用）。
- 结论：**Skydive 确为 OpenAI 官方产品，来源保留**；但它是闭源产品，**内部模型、协议与实现均不可见**，本文件只引用 [S1] 能证明的可观察行为，不引用媒体对「10x/17x/26x」等数字作技术结论（见 1.3）。

### 1.2 2026-12-27 抓取重试记录（此前超时项）

| 目标 | 2026-12-26/27 前次结果 | 2026-12-27 重试 | 结果 |
| --- | --- | --- | --- |
| MiniSkydive `agent/reflector.py` | raw 超时 | raw.githubusercontent.com 直取 | **HTTP 200**，读到 `PostActionReflector`、`evaluate`、`evaluate_with_recall`、`evaluate_with_bash`、`cleanup_proactive_state`；严格 JSON 键 `task_completed/should_continue/next_action_plan` |
| MiniSkydive `context/memory.py` | raw 超时/ECONNRESET | GitHub Contents API（base64 解码） | **HTTP 200**，21,470 字节，sha `a438269c…`；核对到 `SharedKVCacheMemory32K`、不可变 system prompt、`pin_prefix_tokens`（默认 4096）、90%→65% 滞回压缩、append-only 交替回合、`_maybe_block_evict` |
| Open Skydive `docs/observations.md` | raw 超时 | GitHub Contents API | **HTTP 200**，4,565 字节，sha `ac7a8ce9…`；核对到本地流式语音、稳定子句即可开始动作、新请求取消旧动作队列、指针/键盘接管中断、Esc×2、Guide 模式拒绝激活动作、Dual 默认用 Valen 4B 独立定位/风险核对 |
| Open Skydive `docs/performance.md` | raw 超时 | GitHub Contents API | **HTTP 200**，65,517 字节，sha `05feef02…`；核对到 30 任务公开基准、30/30（controlled fixture 10/10 + simulated protocol 20/20）、明确写「Real desktop success rates remain unmeasured」 |
| OpenAI 帮助页 | 前次 DNS 失败 | help.openai.com 直取 | **HTTP 200**，正文完整（见 S1 引用的行为条目） |
| MiniSkydive README | 2026-12-26 成功 | 2026-12-27 raw 超时 | 仍以 2026-12-26 成功抓取版为准 |
| openai.com 公告页 | 2026-12-27 直接抓取 ENOTFOUND | 搜索摘要 | 官方正文摘要可见；行为证据改用 S1 |

重试结论：此前所有**曾被当作不确定**的关键源码/文档现已核对（S5、S6、S9、S10），可以作为 S1–S4 基线依据；仍未直接核对的只剩下 1.3 列出的条目。

### 1.3 未核实 / 仅 README / 排除项（不进入结论）

| 条目 | 来源/原表述 | 未核实原因 | 处理 |
| --- | --- | --- | --- |
| MiniSkydive「约 320 ms 响应延迟」 | 仅见二次媒体（Pandaily 报道） | README、源码、Skydive-Arena 文档均未给出该数字 | **从对照表与结论中移除**，本文件不再引用 |
| MiniSkydive OSWorld-Verified / OmniInteract 分数（47.5%、47.2% 等） | [S3] README 自述 | 项目自评，未独立复跑 | 仅作为项目自述（C 级），不作 OurSky 目标标尺 |
| Skydive-Arena 各方法得分（Skydive 814.7、MiniSkydive 453.0 等） | [S7] README 自述 | 项目自评，未独立复跑 | 只用于说明「存在 13 任务公开基准」这一事实，不引用具体分数 |
| Open Skydive 逆向分析细节（Mach-O 函数数、bundle、SHA 等） | [S9] 自述 | 未独立复核其逆向产物 | **不作为产品能力结论**，只引用其公开行为描述（如双模型核对、Guide 模式） |
| Freefall 的 benchmark 数字（100 例离线 100/100、延迟 p50 表） | [S11] README 自述 | 未独立复跑 | 仅作为项目自述（C 级）引用示例 |
| awesome-skydive-agents 的 160 agents / 13 benchmarks 等统计 | [S12] 索引页快照（2026-12-18） | 未独立计数 | 仅用于导航，不引用数字 |
| OpenAI「10× / 17× / 26×」速度倍率 | [S2] 公告与媒体转述 | 厂商宣称，测试条件未公开 | 只注明「厂商宣称」，不作技术结论 |
| OpenAI 使用的模型/协议/内部机制 | 闭源 | 不可见 | 不作结论 |
| MiniSkydive `run_bash` 的沙箱边界（30 秒、危险命令黑名单） | 二次媒体描述，未在源码核对 | 本次未读 `bash_tool.py` | 标注为未核实，不进入对照结论 |

### 1.4 已核实事实摘要（只列可直接指回原文的条目）

- **OpenAI Skydive**（[S1]）：文字或语音实时下达需求；「Skydive can start working before you finish speaking」；看到屏幕需用户授权；可在执行中给新指令（官方示例「Keep the bar chart, but put the legend on the right」）；屏幕叠加指针/绘图/便签且可清除；移动鼠标或打字会暂停但部分动作可能继续；Mac 上 1 秒内按两次 Esc 停止任务；动作速度（Action speed：Deliberate/Balanced/Fast）与模型速度（Model speed：Default/Fastest，Pro 500）分开；用量与 ChatGPT Work/Codex 共享、50% 时暂停并询问；官方声明不保留 Skydive 应用的视频/音频且不用于训练。
- **MiniSkydive**（[S3][S5][S6][S7]）：实时流式（边听边做）、快动作与慢规划、Computer Memory；`PostActionReflector` 是后置低思考 JSON 复核（严格输出 `task_completed/should_continue/next_action_plan`，可调用 `recall_history`/`run_bash`）；`SharedKVCacheMemory32K` 为快慢共享的 append-only 记忆（不可变 system prompt + pin 前缀 4096 tokens + 90%→65% 滞回压缩，把淘汰轮次压成一条带时间戳摘要并指向 `history.txt`）；Skydive-Arena 为 13 个交互式任务的公开基准。
- **Open Skydive**（[S8][S9][S10]）：本地流式语音，稳定子句可在用户继续说话时开始一步；新请求取消前一个动作队列；指针/键盘接管中断，恢复需显式操作；Esc×2 退出控制；点击穿透层可画标签/椭圆/矩形/箭头/路径，Guide 模式拒绝激活动作；默认对 click/text/keypress/drag 做桌面审核（导航和滚动可能直接执行）；Dual 模式用独立模型（默认 Valen 4B）在未标注帧上定位并核对风险；公开 30 任务基准（30/30，且明确说明真实桌面成功率尚未测）。
- **Freefall**（[S11]）：变化门控、带时间戳的连续屏幕；规划器逐行流式输出命令并在每行完成时执行；快决策模型回答是/否/选哪个；任意模型供应商；CLI 默认 dry-run、App 默认 Background 模式，另有 Drive/Guide；发送/删除/购买/付款/输入凭据前确认；Esc×2 停止一切；密码与安全字段值永不读取/发送；无遥测。

## 2. 这些产品「达到的程度」是什么（六项系统能力，逐条附证据）

1. **实时闭环**：持续看屏且只发送变化帧、带时间戳（[S11] Freefall 变化门控；[S9] Open Skydive 本地捕获为每次视觉决策提供最近帧）；用户未说完即开始动作（[S1] OpenAI Skydive；[S9] Open Skydive 稳定子句即可开始）；随时打断（[S1] Stop/Esc×2；[S9] Esc×2；[S11] Esc×2）。
2. **快慢双脑 / 决策分层**：快决策模型回答是/否/选哪个（[S11] Freefall 决策模型）；独立核对定位与风险（[S9] Open Skydive Dual，默认 Valen 4B）；后置低思考独立复核（[S5] MiniSkydive `PostActionReflector`）；快慢共享上下文（[S6] MiniSkydive `memory.py`）。
3. **全渠道输入**：文字+语音随时切换（[S1] OpenAI Skydive；[S8] Open Skydive 语音/文字）；本地流式语音识别（[S8][S9] Open Skydive；[S3] MiniSkydive 内置 SenseVoice-Small int8；[S11] Freefall 本地 Whisper 等）。
4. **可校准 GUI 操作**：真实系统输入（[S8] Open Skydive 三端；[S11] Freefall 真实输入与安全门）；悬停/点击前核对目标（[S9] Dual 独立核对）；移动/输入即中断并保留已完成（[S1] 移动鼠标或打字可暂停；[S9] 接管中断）。
5. **可验证结果**：独立核验步骤是否完成（[S5] MiniSkydive 复核 JSON；[S9] Dual）；无进展/重复失败处理（[S11] Freefall 安全门与停止；[S6] MiniSkydive 复核失败降级为「invalid reflection JSON」）；[S10] Open Skydive 明确「真实桌面成功率尚未测」——诚实标注评测边界本身也是水位的一部分。
6. **可控风险与成本**：不可逆动作确认（[S11] Freefall 发送/删除/付款/凭据必确认）；模式分离（[S11] dry-run/background/drive/guide；[S9] Guide 拒绝激活）；用量可见/限流（[S1] OpenAI Skydive 50% 暂停、共享额度）；无遥测/隐私声明（[S11] Freefall 无遥测；[S1] OpenAI 不保留 Skydive 音视频）。

> 与 1.3 一致：以上只写可直接指回 [S1]–[S11] 的条目；被排除项（320 ms、OSWorld 分数、10× 倍率）不出现在本节的结论里。

## 3. 逐项对照：OurSky 现在在哪（每行都有证据编号）

| 能力 | 行业水位（证据/抓取日期） | OurSky 现状 | 差距判断 |
| --- | --- | --- | --- |
| 屏幕采集 | 变化门控+时间戳（[S11] 12-26）；本地捕获持续提供最近帧（[S9] 12-27） | WGC 采集 + `FrameChangeTracker` 稀疏哈希变化检测 + `FrameHistory`（2026-12-26 落地）；`see_screen` 按需单帧 | **接近**：缺「变化即触发规划」与时间窗回溯的模型侧消费 |
| 模型循环 | 工具调用循环+无硬上限（本项目既有）；后置独立复核（[S5] 12-27）；快慢共享上下文（[S6] 12-27） | 单一 DeepSeek Flash 工具循环；并行只读/串行写/风险确认/审计/上下文预算；S1-C 已支持执行中改口 | **中等差距**：缺快慢分工与共享前缀 |
| 快慢决策 | 快决策模型（[S11] 12-26）；Dual 双模型核对（[S9] 12-27）；后置低思考复核（[S5] 12-27） | 每轮一次模型调用，等模型回完再整批派发 | **主要差距** |
| 语音 | 本地流式识别（[S8][S9] 12-27；[S3] 12-26）；内置本地 ASR（[S3] 12-26） | 连续语音按话尾静音切句 + 打断播报；Windows 本地/云端识别可配 | **中等差距**：非流式、无全双工；架构位已留 |
| 中途改口 | 官方明确「执行中可给新指令」（[S1] 12-27）；Skydive-Arena C2 覆盖中途语音修订（[S7] 12-26） | 新任务取消旧任务；S1-C 已落地「修订并入当前循环」 | **接近**：后续需真实模型验证改口路径 |
| 记忆 | 快慢共享 append-only 记忆 + 磁盘 `history.txt` + 按时间/轮次回溯（[S6][S5][S3] 12-27/26） | 内存 `ConversationContext` + `RecentConversation` 摘要；不落盘 | **中等差距**：无时间窗/跨应用回溯 |
| 虚拟指针/标注 | 虚拟 AI 光标（[S8] 12-26）；叠加指针/绘图/便签并可清除（[S1] 12-27）；圈/箭头/高亮（[S11] 12-26） | 标注层矩形/圈/箭头、多屏、字幕大小位置；无虚拟指针轨迹 | **接近**：标注已齐，缺指针反馈 |
| 护栏/审批 | 发送/删除/付款/凭据必确认（[S11] 12-26）；Guide 模式拒绝激活（[S9] 12-27）；50% 额度暂停（[S1] 12-27） | 默认完全权限 + 敏感词确认；声音不能批准；无 Guide/dry-run 分档 | **差距**：模式与预算分档单一 |
| 评测 | 13 任务公开基准（[S7] 12-26）；30 任务基准并明确标注真实桌面未测（[S10] 12-27）；100 例离线+真实（[S11] 12-26） | 自身探针与历史真实样例记录（计算器/记事本/Edge/画图/一题） | **主要差距**：无标准化、可复跑基准 |
| 隐私 | 逐应用 allow/observe-only/exclude + 窗口遮罩（[S8] 12-26）；密码与安全字段永不读取（[S11] 12-26）；官方不保留音视频（[S1] 12-27） | 云端看屏需开关；密码框不入快照；审计默认脱敏；无逐应用规则 | **中等差距** |
| 分发/工程 | 安装包/CI/许可证/发布页（[S3][S8][S10][S11] 12-26/27） | 无 LICENSE、无 CI、无安装包、无版本控制 | **差距**：P0-B2 未收口 |
| 本地模型/多供应商 | 任意 OpenAI 兼容端点/本地模型/实时协议（[S3] 12-26；[S11] 12-26；[S8] 12-26） | DeepSeek 兼容端点（自定义 baseUrl）；无本地模型路由/实时协议 | **中等差距** |

### 3.1 现状更新（2026-12-28；上表为 2026-12-26 快照，未改写）

| 能力 | OurSky 现状（2026-12-28） |
| --- | --- |
| 屏幕采集 | S1-A `FrameHistory` 已接入采集服务与 `see_screen`；变化即触发规划未做 |
| 模型循环 | `AgentLoop` 工具循环 + `AgentDecider` 快慢双决策（默认 off）+ `AgentDispatchPolicy` 逐条派发（默认 off）+ C-1 速度档位（默认不变） |
| 快慢决策 | S1-B 已落地 `AgentDecider`（heuristic / openai:<model>，默认 off，真实模型未验收） |
| 语音 | S2-A 准流式（云端可用自动启用；本地默认关）+ S2-B 打断细化 + S2-C 三模式；第 43 轮 TranscriptNormalizer/VAD/意图优化；**V-1 真人复测待用户** |
| 中途改口 | S1-C 已落地并真机验证（revision 并入当前循环） |
| 记忆 | S3-A 时间线记忆（内存、跨应用、`recall_timeline` 默认 off、不落盘） |
| 虚拟指针/标注 | S1-E 落点提示（默认 off）+ 淡入动效；U-1 便签标注 + 标注淡出（默认关）；多屏切换 |
| 护栏/审批 | S2-C 三模式 full/ask/guide；能力分级 `OURSKY_AGENT_PERMISSION_MODE=capability`（默认 off）；C-2 会话用量预算暂停（默认不启用） |
| 评测 | S4-A 13 场景离线基准 + docs/15 基线（真实模型基线待 key）；docs/19 真机矩阵 |
| 隐私 | S3-B 逐应用 allow/observe/exclude + 遮罩（真机验证）；输入拒绝同源 |
| 分发/工程 | S3-C LICENSE Apache-2.0（利宇）+ GitHub Actions CI（未接发布）；S4-C 打包脚本（zip，未签名如实标注）；无 git 版本控制（D-3 待同意） |
| 本地模型/多供应商 | baseUrl 可配（DeepSeek 兼容端点）；无本地模型 / 实时协议（未做） |
## 4. 达标路线（S1–S4；基线依据已在 1.2 重试核对后锁定）

> 基线锁定说明：2026-12-27 已重抓 [S5][S6][S9][S10]，此前超时项均已核对；1.3 的未核实项不支撑路线。路线与 2026-12-26 版一致，仅把「中途改口」等表述对齐到官方证据。

### 阶段 1：把「实时」补上（最高价值）

- **S1-A 连续帧流与时间线**（已落地 `FrameHistory`）：变化门控、按数量/时间淘汰、只读查询；供看屏问答、核验、时间回溯。依据：[S11][S9] 的持续观测思路。
- **S1-B 快慢双决策**：`DecisionProvider` 抽象，离线启发式默认，可配 `OURSKY_AGENT_DECIDER=off|heuristic|openai:<model>`；先接「要不要观察 / 这步完成没 / 动作危险吗」三类；失败回退慢路径、不配置行为不变。依据：[S11] 决策模型、[S9] Dual、[S5] 后置复核。
- **S1-C 执行中改口**（已落地 `AgentRevisionPolicy`+`AgentSteering`）：修订并入当前循环；停止口令仍取消。依据：[S1] 官方「执行中可给新指令」、[S7] C2。
- **S1-D 逐条/分步派发**：模型一次返回多个工具调用时可选逐条派发；默认保持现状。依据：[S11] 逐行流式命令。
- **S1-E 虚拟指针与落点反馈**：执行前在标注层显示落点十字/轨迹并可关闭。依据：[S1] 屏幕叠加指针/绘图、[S8] 虚拟 AI 光标。

### 阶段 2：语音与输入

- **S2-A 准流式转写**：先出首段再接续，去重不丢字。依据：[S8][S9] 本地流式 ASR、[S3] 内置本地 ASR。
- **S2-B 打断细化**：区分「打断播报 / 改口 / 停止」；改口走 S1-C，停止走 Cancel。依据：[S1] Stop/Esc×2、[S9] 接管中断。
- **S2-C 模式分离**：Guide / Ask always / Full 三档，默认仍 Full。依据：[S11] 模式、[S9] Guide 拒激活。

### 阶段 3：记忆、隐私与工程

- **S3-A 时间线记忆（跨应用、仅内存）**：按时间窗查询最近屏幕/操作摘要，脱敏、默认不落盘。依据：[S6] 记忆分层与回溯（我们不做 `history.txt` 落盘，除非用户另行批准）。
- **S3-B 逐应用隐私规则与窗口遮罩**：允许/仅观察/排除 + 应用级遮罩。依据：[S8] 逐应用隐私规则 + 窗口遮罩、[S11] 密码字段不读取。
- **S3-C 工程基线**：`.editorconfig`、`tmp/` 忽略、发布脚本已落地；**LICENSE（许可类型与著作权人）与 CI 平台待用户确认**——候选为 Apache-2.0 或 MIT、GitHub Actions 或其它平台；对应 P0-B2（用户确认前不落库、不计已修复）。

### 阶段 4：基准与打包

- **S4-A 离线基准**：固定 fixture 控制台/测试，输出 `pass_rate / 每步耗时 / 工具调用数 / tokens`，可 `--json`，无网络无密钥。依据：[S7] 13 任务基准、[S10] 30 任务基准的「题面+可复跑脚本」形态。
- **S4-B 真机矩阵记录（进行中）**：入口 `tools/Run-RealMatrix.ps1` 与模板 `docs/19-真机矩阵记录.md` 已就绪；真实模型 + 真实桌面 + 多屏/麦克风待补跑，与 `docs/14` A21 指标对照（≤12 s、≤7 次调用、≤13.2 万 tokens）。
- **S4-C 打包（已落地）**：`tools/Publish-Release.ps1`（`-SelfContained`、`BUILD-INFO.json` 如实标注未签名）+ `docs/20-打包与发布说明.md`；未配置签名证书与自定义图标（如实说明）。

### 微调（达标之后）

- 节奏：先 S4-A 稳定 5 次≥4 次通过，再调提示词/参数；不做应用专用写死映射（沿用 `docs/14` 通用能力原则）。
- 视觉细节：虚拟指针动画、标注淡出、字幕位置记忆、深浅色主题（依据 [S3] Windows 主题与 [S8] 胶囊/抽屉形态，均为外观观察，不代表实现）。

## 5. 不做什么（从已核实材料反推的边界）

- 不复制其它项目代码/模型权重；引用设计时标注来源（[S3] Apache-2.0、[S11] MIT、[S8] Apache-2.0）。
- 不做云端容器替本机执行（OurSky 本机离线定位不变）；全双工先补 S1-A–S1-D，再评估是否引入实时模型协议（当前 DeepSeek 端点无实时接口）。
- 不放松 `docs/00` 第 4 节不变量：发送/删除/付款仍确认；声音不能批准；用户接管优先。
- 不把 [S1] 等官方页面未写明的内部机制当作事实；不把 1.3 的未核实项写进结论。
- 默认行为变更（如默认切到能力分级、默认改模式）须用户确认；新能力全部有开关与降级路径。

## 6. 验收口径

- 每批：先补**会失败的测试**，再实现；`dotnet build` 0 警告 0 错误、`dotnet test` 全绿。
- 涉及模型的批次（S1-B/S1-D/S4-A/S4-B）必须有「无模型也能跑」的降级路径，并在真实模型环境补一次记录（本机若无密钥，如实写「未执行」）。
- 涉及桌面的批次（S1-A/S1-E/S2-A/S3-B）自动测试用确定性替身；真实环境验收由用户机器执行并回填记录。
- 本文件所有结论引用 [S1]–[S11]；[S12] 仅作导航；1.3 项不得作为结论依据。

## 7. 参考链接（含抓取日期）

- [S1] OpenAI Support：[Using Skydive on Mac and Windows](https://help.openai.com/en/articles/20001745-using-skydive-on-mac-and-windows)（2026-12-27，HTTP 200）
- [S2] OpenAI：[Meet Skydive](https://openai.com/index/meet-skydive/)（2026-12-27，直抓 DNS 失败，摘要可见）；[中文版](https://openai.com/zh-Hans-CN/index/meet-skydive/)
- [S3] [MiG-NJU/MiniSkydive README](https://github.com/MiG-NJU/MiniSkydive/blob/main/README.md)（2026-12-26，HTTP 200）
- [S4] [MiniSkydive git tree](https://api.github.com/repos/MiG-NJU/MiniSkydive/git/trees/main?recursive=1)（2026-12-26，HTTP 200）
- [S5] [MiniSkydive reflector.py](https://raw.githubusercontent.com/MiG-NJU/MiniSkydive/main/src/skydive_agent/agent/reflector.py)（2026-12-27，重试 HTTP 200）
- [S6] [MiniSkydive memory.py](https://github.com/MiG-NJU/MiniSkydive/blob/main/src/skydive_agent/context/memory.py)（2026-12-27，API 200，sha `a438269c7d79cb6b40515d9f57d8b30e03cc1f44`）
- [S7] [MiniSkydive skydive-arena README](https://github.com/MiG-NJU/MiniSkydive/blob/main/skydive-arena/README.md)（2026-12-26，HTTP 200）
- [S8] [Valen-Team/open-skydive README](https://github.com/Valen-Team/open-skydive/blob/main/README.md)（2026-12-26，HTTP 200）
- [S9] [Open Skydive docs/observations.md](https://github.com/Valen-Team/open-skydive/blob/main/docs/observations.md)（2026-12-27，API 200，sha `ac7a8ce96eee72e7f1f4d49f27eb135ce2aef190`）
- [S10] [Open Skydive docs/performance.md](https://github.com/Valen-Team/open-skydive/blob/main/docs/performance.md)（2026-12-27，API 200，sha `05feef024ae4c1c99b326fb8d3bab107720f2cb3`）
- [S11] [walidboulanouar/freefall README](https://github.com/walidboulanouar/freefall/blob/main/README.md)（2026-12-26，HTTP 200）
- [S12] [awesome-skydive-agents](https://github.com/RealtimeAgents/awesome-skydive-agents/blob/main/README.md)（2026-12-26，HTTP 200；仅导航）

## 变更记录

- 2026-12-26：创建：对照 OpenAI Skydive、MiniSkydive、Open Skydive、Freefall，提出六项系统能力与 S1–S4 达标路线；当时 MiniSkydive `reflector.py`/`memory.py` 与 Open Skydive `observations.md`/`performance.md` 抓取超时，未核实项未单列。
- 2026-12-27：按用户要求补充：① 全部来源加原始链接与抓取日期，新增证据等级（A 官方一手 / B 源码 / C 项目自述 / D 二次媒体）与证据编号；② 第 1.2 节记录 2026-12-27 重试结果——`reflector.py` 重试 HTTP 200、`memory.py` 走 GitHub Contents API HTTP 200（sha `a438269c…`）、Open Skydive `observations.md`/`performance.md` API 200（sha `ac7a8ce9…`/`05feef02…`）、OpenAI 帮助页 HTTP 200；③ 第 1.1 节核实「官方 OpenAI Skydive」归属属实（OpenAI 帮助中心 + 官方公告），保留来源，并说明闭源、内部实现未知、只引用官方可观察行为；④ 新增第 1.3 节未核实/仅 README/排除项，将「MiniSkydive 约 320 ms」「OSWorld/OmniInteract 分数」「Skydive-Arena 得分」「Open Skydive 逆向细节」「Freefall benchmark 数字」「awesome 索引统计」「OpenAI 10×/17×/26× 倍率」「MiniSkydive run_bash 沙箱边界」「OpenAI 内部模型/协议」列为未核实，并**从第 2、3 节结论中移除 320 ms 等未核实表述**；⑤ 第 4 节 S1–S4 基线标注为「1.2 重试核对后锁定」。
**外部刷新（2026-12-28 抓取，来源见 [S1][S9][S11][S12] 页面快照）**：

- OpenAI Skydive 页面 2026-12-18 更新：**已接入 Windows 版 ChatGPT 桌面应用**；官方提供**模型速度「默认/最快」**与**鼠标速度可调**（调慢便于追踪光标/调快最快移动）。
- awesome-skydive-agents News：Freefall 0.3.0（2026-12-17）新增可选全双工 Live voice；Open Skydive 0.6.4（2026-12-24）提供 Windows x64 exe（**未签名**）；openSkydive（ThinkFlowLab，Apache-2.0）。
- 对照：模型速度已有 C-1（`OURSKY_AGENT_MODEL_SPEED`）；**鼠标速度本轮新增 `OURSKY_MOUSE_SPEED=slow|normal|fast`（默认 normal 不变）**；全双工已评估不投入（`docs/21`）；Windows 端已支持；许可证 Apache-2.0。以上为公开页面快照，未独立复核其源码/实现。
