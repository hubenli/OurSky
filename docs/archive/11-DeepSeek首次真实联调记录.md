# DeepSeek 首次真实联调记录

> 本文只记录一次经用户明确要求发起的真实 API 烟测与脱敏后的结果；不包含 API Key、完整请求头或可复原的凭据。  
> 这次成功只证明真实图文链路跑通，不等同于完成 C3.1–C3.4 全部真实验收。

## 1. 调用信息

| 项目 | 实测值 |
| --- | --- |
| 调用时间 | 2026-12-25 13:32:16 +08:00 |
| 本机环境 | Windows 10.0.26300 x64，.NET SDK 10.0.403，Debug 构建 |
| 端点 | `POST https://api.deepseek.com/chat/completions` |
| 请求模型 / 响应模型 | `deepseek-flash` / `deepseek-flash` |
| 协议模式 | OpenAI 兼容 Chat Completions；`response_format={"type":"json_object"}`；`thinking={"type":"disabled"}`；`max_tokens=1024`；非流式 |
| 凭据来源 | 用户已保存在 DSH 本机凭据引用中的 `DEEPSEEK_API_KEY`；仅在探针子进程内注入为 `OURSKY_VISION_API_KEY`，调用结束即丢弃，不复制进仓库 |
| 网络路径 | 本机系统代理 `127.0.0.1:7890`（仅通过探针环境变量指定本次使用） |
| 测试工具 | `tools/OurSky.DeepSeekProbe`，参数 `--scenario smoke` |
| 响应标识 | `f808c125-a325-4e7f-9be7-88acd5b76340` |
| 结束原因 / 完整性 | `stop` / `IsComplete=true` |
| 本地校验 | `VisionResponseValidator` 通过（`locallyValid=true`，无拒绝原因） |
| 客户端计时 | 约 **1200 ms**（仅包含客户端构造、HTTP 往返与解析；不是多轮时延基线） |

依据的官方文档（调用前查阅）：

- [图像理解](https://api-docs.deepseek.com/zh-cn/guides/vision/)：`deepseek-flash` 支持内联 Base64 PNG；`content` 使用文本块 + `image_url` 数据 URL。
- [JSON Output](https://api-docs.deepseek.com/zh-cn/guides/json_mode/)：提示中必须含 `json` 与样例，返回可能为空白或截断，需要本地兜底与 `max_tokens`。
- [Chat Completions API](https://api-docs.deepseek.com/zh-cn/api/create-chat-completion/)：`thinking`、`finish_reason`、`usage` 等字段形状。
- [自动电脑操作](https://api-docs.deepseek.com/zh-cn/guides/computer_use/)：客户端自行执行动作并向模型回传；本项目仍保持“模型输出无本地执行权”，本次没有任何动作派发。

## 2. 发送的测试数据

不读取用户真实屏幕、文件、剪贴板或聊天内容。探针在内存中用 WPF 绘制固定的 **720×420** 合成测试页并编码为 PNG：

- 顶部蓝色标题栏文字：`OurSky 视觉联调测试页`
- 页面副标题：`合成测试画面 · 不含真实屏幕内容`
- 绿色状态卡：`当前状态：运行中`
- 右侧蓝色按钮：`运行`
- 示例输入框：`复核意见：周五复核`
- 底部说明：`本页仅用于验证真实视觉 API 的图片输入与结构化输出。`

离线 `--dry-run` 验证同一生成器产出合法 PNG：35,643 字节，SHA-256 `4821E7232C31D7191FF63F0D5511F5090517DD8C89D73786C6311C72174A55D0`。图像只在内存中，不落盘、不提交。

用户提示词：

```text
请读取图片中的页面标题和运行状态。只回答你实际看到的内容，不要执行任何操作。
```

真实请求只有一条 `system` 与一条 `user` 消息；`user.content` 是数组，包含一个 `text` 块和一个 `image_url` 数据 URL（`data:image/png;base64,...`），没有外部图片链接。

## 3. 真实返回（脱敏后的解析结果）

模型最终 `content` 是合法 JSON，经 `DeepSeekVisionProtocol.ParseCompletion` 解析；没有把思维链或原始请求透露给用户界面。

- `answer.visibleText`：

  > 页面标题为“OurSky 视觉联调测试页”，当前状态显示为“运行中”。

- `answer.needsClarification`：`false`
- 准确性对照（合成页真值）：标题与状态两处均正确；这只是一次简单清晰合成图的烟测，不能外推为真实应用定位准确率。
- 模型额外返回了两个图像像素标注（提示只要求读取文本，没有要求画框；标注仅供候选展示，未执行任何本地动作）：

  | 标签 | 目标描述 | x | y | width | height | 单位 |
  | --- | --- | ---: | ---: | ---: | ---: | --- |
  | 页面标题 | 页面顶部蓝色标题栏中的页面标题 | 30 | 20 | 470 | 45 | 图像像素 |
  | 运行状态 | 绿色边框状态框中的当前状态文字 | 40 | 155 | 400 | 80 | 图像像素 |

- `plan`：`null`；计划步骤数 **0**；本次没有生成或执行任何控制计划。
- 本地执行计数：0；未调用 P5 执行器、未操作真实应用。

## 4. 用量

| 计数 | 实测值 |
| --- | ---: |
| `prompt_tokens` | 746 |
| `completion_tokens` | 112 |
| `total_tokens` | 858 |
| `prompt_cache_hit_tokens` | 0 |
| `prompt_cache_miss_tokens` | 746 |
| `reasoning_tokens` | 0 |

仅据此记录 token 用量；未做多请求费用统计或预算结论。

## 5. 本次接入完成的范围

- `DeepSeekVisionClient` 已由骨架替换为真实适配器：
  - 带 Bearer 密钥访问官方 `/chat/completions`；日志不写密钥或原始响应。
  - 单张 PNG/JPEG/GIF/WebP 通过内联数据 URL 发送；纯文字请求绝不附 `image_url`；单图超过 32 MiB 在本地拒绝。
  - 使用 JSON Output；默认非思考模式、`max_tokens=2048`（探针为省量设为 1024）；`finish_reason != stop` 标记为不完整。
  - 解析 `answer`、`annotations`、候选 `plan`、`usage`、模型名、结束原因与响应 ID；`TaskId` 永远由本地生成。
  - 缺失/非法 `sensitivity` 直接判协议错误；未知动作交给 `VisionResponseValidator` 拒绝；不把模型输出当执行授权。
  - HTTP 401/402/403/404/429/5xx、网络失败、超时映射为脱敏错误分类，不把服务端原始响应回显给用户。
- `VisionResponseValidator` 新增拒绝 `IsComplete=false`（`response_incomplete`）与空答复正文（`answer_missing_text`）。
- 新增 `tools/OurSky.DeepSeekProbe`：默认 `smoke` 合成图问答，另有 `locate`、`rewrite` 场景及 `--dry-run` 离线渲染检查；输出脱敏 JSON，不含密钥。
- 默认配置仍为 `SimulatedVisionClient`；只有显式设置 `OURSKY_VISION_LIVE=1` 并由进程环境提供 `OURSKY_VISION_API_KEY` 才选择真实客户端。本轮真实 Key 仅注入探针子进程，未写入用户级/系统级环境变量，也未写入任何仓库文件。

## 6. 复现（不在命令或源码中写密钥）

```powershell
# 由启动环境提供凭据；不要把真实值写入脚本或提交
$env:OURSKY_VISION_API_KEY = '<你的 DeepSeek API Key>'
$env:OURSKY_VISION_PROXY = 'http://127.0.0.1:7890'   # 若直连可用可省略
dotnet run --project tools/OurSky.DeepSeekProbe -c Debug -- --scenario smoke
```

输出应为退出码 0、`locallyValid=true`，且只含脱敏结果。离线检查：

```powershell
dotnet run --project tools/OurSky.DeepSeekProbe -c Debug -- --dry-run
```

## 7. 尚未完成（不得混淆）

- 未完成 C3.1：尚未用真实服务验证“运行中→已暂停”等状态变化的连续多轮对比、追问改写不带图。
- 未完成 C3.2：未做真实窗口移动/滚动/同名/缺失后的标注校正与歧义澄清。
- 未完成 C3.3 的真实模型注入段：本地校验与模拟 F3 仍通过；尚未用真实服务对空白/越界/未知动作/诱导提示进行成组测试。
- 未完成 C3.4：真实认证失败/限流/超时/部分响应仅做了 Mock HTTP 单测，未蓄意对线上服务做破坏性测试；ASR/TTS 仍为 stub。
- 未通过真实 GUI/WGC 的单帧路径跑本次探针：本次使用合成 PNG 直连真实客户端，不含 WGC 实时采集、主窗绘制或最终用户屏幕链路；没有读取真实屏幕。
- 模拟视觉仍是默认；未实测算力/费用预算、多轮 P95 时延、真实画面准确率，也未声称已完成完整真实 DeepSeek 验收。
