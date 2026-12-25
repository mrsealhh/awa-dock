<p align="center">
  <img src="docs/assets/icon.png" width="104" alt="AwaDock 图标" />
</p>

<h1 align="center">AwaDock · AI Coding Agent 工作台</h1>

<p align="center">
  <b>把 AI Coding Agent 装进一张随你摆放的工作台。</b><br/>
  多场会话左右并排、浮窗随手拖到边缘吸附、六种布局模板；<br/>
  同时把本机 <b>OpenCode / Claude Code / Codex</b> 的思考、工具调用、Diff、Token 用量与子 Agent 会话，通过 <b>Agent Client Protocol（ACP）</b> 实时收进同一个桌面窗口。
</p>

<p align="center">
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10%20%2F%20C%2314-512bd4?style=flat-square" />
  <img alt="AwAUI" src="https://img.shields.io/badge/AwAUI-0.3.8-1b6fc9?style=flat-square" />
  <img alt="platform" src="https://img.shields.io/badge/platform-Desktop%20%7C%20WebAssembly-0f766e?style=flat-square" />
  <img alt="tests" src="https://img.shields.io/badge/tests-628%20core%20%2B%20242%20headless%20UI-22a06b?style=flat-square" />
  <img alt="ACP" src="https://img.shields.io/badge/ACP-v1%20stdio%20JSON--RPC-1f6b52?style=flat-square" />
  <img alt="NativeAOT" src="https://img.shields.io/badge/NativeAOT-~23%20MB-d97706?style=flat-square" />
  <img alt="license" src="https://img.shields.io/badge/license-MIT-f0a24a?style=flat-square" />
</p>

> 🎮 **在线试玩（免安装，浏览器 WebAssembly 离线演示）**：<https://mrsealhh.github.io/awa-dock/>
> ✨ **直达 Agent Hub（深色）**：<https://mrsealhh.github.io/awa-dock/?dark=1&tool=agents&fresh=1>
> ⬇️ **Windows 便携版（NativeAOT 单文件，约 23 MB，免安装）**：<https://github.com/mrsealhh/awa-dock/releases/latest/download/AwaDock.exe>
> 🏆 参赛作品：**AwAUI 24 小时 AI 造物赛**（2026-12-23 ~ 12-24），当前 **v1.8.0**

![AwaDock 桌面端 · 浅色主界面](docs/assets/screenshot-light-main.png)

---

## 这是什么

**AwaDock** 是一款用**纯 C# + [AwAUI](https://awaui.com)（0.3.8）** 从零实现的跨平台 AI 编程工作台，
交互概念致敬 [OMP Studio](https://github.com/the-snowpear/omp-studio) 的「窗口化可摆放工作台」，
但**全部界面、停靠布局引擎、Agent 事件解析器与演示数据都是独立编写的 C# / `.awaui` 实现**（未复制其任何 Electron / React 代码或资源）。

它要解决的真实痛点：

| 日常痛点 | AwaDock 的回答 |
| --- | --- |
| 同时跑两三个 AI 任务，只能开一堆终端窗口来回切，看不清谁在干嘛 | **窗口化工作台**：每场会话一张带系统蓝标记的窗口，左右并排 / 三列 / 四宫格随意摆；从侧栏或顶栏拖出来就是浮窗 |
| 想一边看 Agent 改代码，一边盯 Diff / Token / 子 Agent | **六种布局模板 + 边缘吸附 + 可拖分界线**；右侧 Changes / Git / Agent Hub / Token 用量面板随焦点会话联动，也能弹出成浮窗 |
| 终端里的 Agent 输出一闪而过，工具结果和 Diff 难回看 | **对话流结构化渲染**：用户气泡、Markdown 回答（标题 / 列表 / 表格 / 行内代码 / 代码块）、可折叠思考过程、工具卡片（命令、输出、Unified Diff 带行号）、子 Agent 卡片，全部实时流式回流 |
| 各家用不同 JSON 事件格式，没有统一视图 | **内置 ACP（Agent Client Protocol v1）stdio 客户端**：`opencode acp` 直连，处理 `initialize / session/new / session/resume / session/prompt / session/cancel` 与 `session/update`，并把工具调用、Diff、权限请求、Token 用量与子 Agent 会话归一化成同一套事件流；Claude Code / Codex 检测到 ACP 适配器时自动切换，否则回退内置 JSONL / stream-json 解析器 |
| 在线工具要上传代码与密钥 | **本地优先**：桌面端只通过本机 CLI 执行，凭据沿用各 CLI 自身登录态，AwaDock 不保存任何密钥、不上传代码；浏览器端是完全离线的演示模式 |
| 小工具界面粗糙、重启后布局没了 | 「浅色晴空 / 深色午夜」Apple 风格双主题：清透白面 / 低眩光石墨、发丝线分隔、系统蓝强调，无渐变无光晕；内嵌 Noto Sans SC；布局、主题、后端选择、会话历史与工作区自动持久化（重启恢复窗口位置、分屏与历史会话） |
| 手动去 GitHub 下载新版本太麻烦 | **应用内自动更新**：启动约 3 秒后静默检查 GitHub Releases，发现新版本在侧栏与设置页提示；流式下载 `AwaDock.exe` 并校验 `SHA256SUMS.txt`，由独立 PowerShell 助手等待旧进程退出后备份、替换、重启，失败自动回滚；支持跳过版本与关闭自动检查 |
| 想换模型 / 思考强度 / 模式或调用斜杠命令，只能切回终端 | **ACP 会话控制**：输入框上方提供「模型 / 思考 / 模式」配置芯片与可滚动选项面板，通过 `session/set_config_option` 实时切换并持久化；`available_commands_update` 驱动 `/` 斜杠命令按钮与输入前缀过滤建议，直接作为 prompt 发送 |
| Git 面板只能看状态，提交 / 推送还得开终端 | **Git 操作面板**：逐文件暂存 / 取消暂存、全部暂存 / 取消暂存、提交说明输入与提交、Fetch / Pull（仅快进）/ Push / 刷新；忙碌态、结果摘要与失败提示，浏览器演示保持只读 |
| 想确认工作区里有什么文件、快速预览或直接改两行 | **工作区文件面板 + 文本编辑器**：右侧栏「工作区文件」列出项目文件（忽略 `.git/bin/obj/node_modules` 等），支持路径筛选、文本 / Markdown 预览、Ctrl+S 编辑保存、脏状态与切换确认、语言与大小标识、二进制 / 截断保护，并支持栅格图片内联预览 |
| 改坏了代码 / 对话跑偏了，想回退到某一回合之前 | **Time Travel 回合快照**：每轮结束自动保存工作区快照与对话边界，按文件展示新增 / 修改 / 删除与行级差异预览；可选「恢复代码 / 恢复对话 / 全部恢复」，恢复前自动写出备份，运行中的会话拒绝恢复 |
| 会话越开越多，找不到上次的讨论，改个名、删掉或归档要翻配置 | **会话管理与命令面板**：会话重命名 / 删除 / 归档 / 取消归档、Markdown 与 JSON 导出、跨会话全局搜索（标题 / 消息 / 工具输出 / Diff）、`Ctrl+K` 搜索与 `Ctrl+Shift+P` 命令面板（布局、面板、主题、新建会话等一键盘执行） |
| Git 只能提交，切分支 / 开 worktree / 看提交历史还得切终端 | **Git 进阶面板**：本地分支列表与切换 / 新建、Worktree 列表 / 创建 / 移除 / 一键切换工作区、带图形前缀与 ref 标签的提交图；文件级 hunk 差异查看与「暂存此块 / 取消暂存此块」，提交详情（文件统计 + patch 预览）；与暂存 / 提交 / Fetch / Pull / Push 共用同一面板 |
| 模型、账户和不同角色的模型偏好只能记在脑子里，切模型要手改 CLI 配置 | **模型与账户中心**：内置 OpenCode / Claude Code / Codex / Anthropic / OpenAI / DeepSeek / Ollama / 自定义供应商预设；账户支持 CLI 登录 / OAuth / 环境变量引用（只存变量名不存明文密钥）；按主对话 / 规划 / 子 Agent / 提交 角色维护模型配置（模型 / 思考强度 / 模式），一键应用到当前 ACP 会话并持久化 |
| MCP、Skills、Plugins 散落在配置文件里，增删启停要手改 JSON | **扩展中心**：右侧「扩展」面板管理 MCP 服务器（本地 / 远程、启停、增删）、Skills（自动发现工作区与全局技能、正文预览）、Plugins（增删启停）；保留 `opencode.json` 未知字段与 `$schema`，原子写回，重载提示新会话生效；不启动任何 MCP 进程，配置交由 CLI 读取 |
| 出了问题只能翻终端，Agent 跑完 / 出错时切走就错过 | **诊断日志中心 + 系统通知**：底部面板新增「诊断日志」页签，自动记录 Toast、Agent 回合 / 权限等待、文件保存等事件；级别 / 来源 / 关键词过滤、Markdown / JSON 导出、清空；Agent 完成 / 失败触发桌面系统通知并可持久化开关 |
| 文件只能一个个打开、不能新建 / 重命名 / 删除，外部改过再保存会直接覆盖 | **多标签编辑器 + 文件操作**：工作区文件面板支持新建 / 重命名 / 删除、多标签独立草稿与脏状态圆点、未保存关闭确认；保存前做内容版本校验，外部已修改时弹出冲突横幅（重新加载磁盘版本 / 覆盖保存 / 继续编辑） |
| MCP 配置写好了但不知道能不能连上、有哪些工具 | **MCP 真实探测**：扩展中心逐个或「探测全部」：本地 stdio 启动（无 shell 包装、环境变量展开、6 秒超时、进程树清理）与远程 Streamable HTTP（JSON / SSE、会话头、2 MB 上限）完成 `initialize → tools/list`，展示状态、耗时、工具数量与可展开工具清单 |
| 界面只有中文，无法切换语言 | **国际化基础 + 中英切换**：AOT 安全的 1014 条词条表（zh-CN / en-US 全量对齐与占位符一致性测试）、设置页语言开关与持久化；外壳 / 标题栏 / 布局 / 侧栏 / 命令面板 / 会话对话框 / 设置以及 Files / Git / TimeTravel / Diagnostics / Terminal / Profiles / Usage / Agents / Changes / ChatPane 面板全部英文化，默认中文文案不变 |
| Agent 可接的工具越来越多，一个个硬编码/直接集成进工作台既臃肿又拖慢模型 | **参考 Magpie 的按需能力接入（Capability Library + Tool Hub）**：扩展中心新增「能力库」页签，从内置离线目录或自定义 HTTPS 目录按需下载安装 MCP / Skills / Plugins 能力包（SHA-256 校验、体积上限、原子写入与失败回滚、可卸载），而不是把所有工具直接集成进应用；右侧新增「工具索引」面板，聚合已探测 MCP 工具 / Skills / Plugins / 内置能力，搜索排序、预算内固定激活并导出 Markdown / JSON 能力清单与 `tool_search` 规格，避免一次性向 Agent 暴露全部工具 |

### 真实能力，不是静态效果图

- **真实 ACP 接入（桌面端默认）**：本机已安装并登录的 `opencode` 通过 `opencode acp` 建立 **JSON-RPC 2.0 over stdio** 连接；发送消息即真正执行 prompt，流式回流思考 / 文本 delta、工具卡片与 Unified Diff、会话标题、Token 用量与费用，并支持 `session/cancel` 取消后继续。已用本机 `opencode v2.6.6` 实测：`--agent-check opencode "Reply with exactly: OK" --twice` 两轮续聊保持同一 `sessionId` 并记住 `PLUM-42`；`--cancel-ms 1500` 正确中止并返回 `RESULT: CANCELLED`；子 Agent 委托场景实时收到 `opencode/session/child_update` 并渲染为子 Agent 卡片。
- **真实子 Agent 跟踪**：声明 `opencode/child-session-updates` 后，OpenCode 在父会话之外推送子会话状态（created / running / completed）、思考 / 文本、工具调用与输出；AwaDock 将它们聚合进子 Agent 卡片并在 Agent Hub 展示，即使 parent `session/prompt` 已返回 `end_turn` 也会继续等待迟到的子会话输出。
- **交互式权限审批**：`session/request_permission` 不再静默放行 —— 输入框上方会弹出授权卡片，展示工具标题、类型、命令 / 路径 / Diff 摘要与 ACP 返回的选项（允许一次 / 总是允许 / 拒绝）；点击后把选择回传给 Agent，停止生成会一并取消挂起请求。无交互处理器（`--agent-check` / 无头测试）时才保留自动允许回退。
- **会话历史持久化**：会话标题、消息流、工具卡片、Token / 费用、归档状态、外部 ACP `sessionId` 与布局通过 `awadock.sessions.v1` 持久化到本机偏好；重启后恢复历史会话，继续发送会通过 `session/resume` 接回同一 OpenCode 会话（运行中状态恢复为闲置，单会话保留最近 60 条并裁剪超长文本）。
- **Time Travel 回合快照**：桌面端按回合把工作区文件（300 个文件 / 单文件 256 KB / 总量 8 MB 上限）与快照索引落盘到 `%LOCALAPPDATA%\AwaDock\time-travel`，恢复代码通过临时文件 + 原子替换写回，恢复前把所有受影响文件写入备份；恢复对话会截断到该回合边界并清理挂起的权限请求与外部会话 id；演示端提供内存快照与能力提示。
- **工作区文件编辑与图片预览**：桌面端通过 `IWorkspaceWriteHost` 原子写回 UTF-8 无 BOM 文本，路径复用工作区越界校验（拒绝 `..` 与绝对路径），1 MB 编辑上限与 2 MB 图片上限保护；浏览器演示端支持内存内保存并即时反映到文件列表与预览。
- **Git 进阶操作**：Core 侧纯函数构造并校验分支名 / worktree 路径（拒绝对选项与 shell 注入的非法输入），解析 `git for-each-ref` 分支、`git worktree list --porcelain`、`git log --graph` 提交图；GitPanel 支持分支切换 / 新建、Worktree 创建 / 移除 / 切换为当前工作区、ref 标签与图前缀渲染。
- **会话管理 / 搜索 / 命令面板**：`SessionExport` 输出 AOT 安全的 Markdown / JSON，`SessionSearch` 做跨会话检索并按标题命中优先排序；`AppStore.Sessions` 统一处理重命名、删除、归档、导出与命令分发，`Ctrl+K` / `Ctrl+Shift+P` / `Esc` 全局快捷键在 `MainView` 绑定。
- **模型与账户中心**：`ModelProfiles` 纯模型 + 源生成 JSON 持久化到 `awadock.profiles.v1`；应用配置时把档案映射到当前会话的 ACP `configOptions` 并复用 `session/set_config_option`，演示会话回退为更新模型显示并提示；账户引用守卫防止删除仍被档案引用的账户。
- **扩展中心**：`ExtensionsCatalog` 解析 / 修改 `opencode.json` 的 `mcp` 与 `plugin`，保留未知字段；Skills 从 `.opencode/skills/*/SKILL.md`、`.opencode/commands/*.md` 与全局配置目录发现并解析 frontmatter；桌面宿主原子写回，演示宿主提供完整内存样例，右上角「扩展」入口（右侧栏第 4 项）打开面板。
- **诊断日志与通知**：`DiagnosticsLog` 提供 500 条环形缓冲、级别 / 来源 / 搜索过滤与 Markdown / JSON 导出；`ShowToast` 与 Agent 回合事件自动入日志；通知开关持久化到 `awadock.notify.enabled.v1`，桌面端通过 PowerShell 隐藏窗口调用 `NotifyIcon.ShowBalloonTip`，非 Windows / 失败时安全降级。
- **Git 部分暂存与提交详情**：`GitPatch` 解析 unified diff 并重建单 hunk 补丁，PowerShell 安全的 Base64 临时文件 + `git apply --cached --whitespace=nowarn`（取消暂存用 `--reverse`）；`git show` 详情解析为文件统计与 patch 预览；全流程有 1 MB 补丁上限与 SHA / 路径注入校验。
- **安全加固（v1.6.0 审核）**：ACP `fs/read_text_file` 重解析点/ADS/设备名防护与 4 MB 上限、`AcpSessionMapper` 加锁、Time Travel 路径白名单 / 重解析点拒绝 / 32 MB 读取上限 / 持久化隐藏条目偏移修正、更新下载 HTTPS 强制与 512 MB 上限、桌面外链仅 http/https、Git 提交摘要误判修复、Diff 头行识别修复、诊断日志凭据脱敏（Bearer / sk- / ghp_ / password 等）、模型配置并发互斥、快照删除竞态与孤儿清理。
- **MCP 真实探测**：`McpProtocol` 纯逻辑构建 / 解析 JSON-RPC 与 SSE，桌面宿主本地 stdio 探测（PATH 解析、`.cmd/.bat` 安全转义、${ENV} 展开、stderr 有界收集、200ms 退出宽限后杀进程树）与远程 Streamable HTTP 探测；工具结果脱敏裁剪（工具名 80 / 描述 500 / 最多 50 展示），探测结果不持久化、配置变更自动失效。
- **国际化**：`Localization` 词条表（1014 条）+ `AppStore.Localization` 持久化 `awadock.lang.v1`；所有界面默认 zh-CN 与既有文案完全一致，切换 English 即时刷新并持久化；27 个命令面板命令标题 / 提示 / 分组以及 Files / Git / TimeTravel / Diagnostics / Terminal / Profiles / Usage / Agents / Changes / ChatPane 面板均已映射英文。
- **按需能力接入（Capability Library）**：`CapabilityLibrary` 校验并解析能力目录与能力包（MCP / Skill / Plugin / Bundle），桌面宿主仅允许 HTTPS、重定向 ≤3、8 秒超时、目录 ≤1 MB / 包 ≤2 MB / 文件 ≤1 MB / 16 文件每包 / 200 包，下载内容强制 SHA-256 校验后再原子写入；仅允许写入 `.opencode/skills` 与 `.opencode/commands` 下的安全路径，拒绝穿越 / 绝对路径 / 保留名 / 忽略目录 / 重解析点；任意写入失败回滚文件、`opencode.json` 与安装清单；卸载只清理清单记录的路径与仍匹配配置的 MCP 项；安装记录写入 `<workspace>/.awadock/capabilities.json`，内置 7 个离线能力包 + 演示端失败包用于测试。
- **工具索引（Tool Hub）**：`ToolHub` 聚合内置本地能力、已探测成功的 MCP 工具、Skills 与 Plugins（去重、最多 500 条、描述 240 字裁剪与脱敏），提供分隔符 / 驼峰感知的分词、名称精确 / 前缀 / 子串 / 来源 / 标签 / 描述分层评分、中文子串匹配、确定性排序与 Top-K（默认 20，上限 100）；固定工具受预算限制（默认 12，范围 1–50，持久化 `awadock.toolhub.v1`）；清单仅导出固定工具并附 `tool_search` 使用指引、预算内裁剪、Markdown / JSON 双格式与 OpenAI 风格 `tool_search` 工具规格。
- **ACP 设置可视化**：设置与关于弹窗展示 ACP 传输（`opencode acp` / JSON-RPC 2.0 over stdio / ACP v1）、支持能力、子 Agent 会话以及 Claude Code / Codex 适配器配置说明。
- **Claude Code / Codex**：两者当前版本没有原生 ACP 入口；桌面端会自动探测 `claude-agent-acp` / `claude-code-acp` / `codex-acp` 适配器，存在即按 ACP 启动，否则回退已实测的 `claude -p stream-json` / `codex exec --json` 一次性 JSONL 通道。设置环境变量 `AWADOCK_LEGACY_CLI=1` 可强制 OpenCode 也走旧 JSONL 通道。
- **离线演示后端（全平台）**：没有配置任何 CLI 也能完整体验「思考 → 读取 → 编辑 Diff → 运行测试 → 总结 + 用量」的流式工作流；浏览器端与桌面端共用同一套 UI 与状态。
- **纯 C# 停靠引擎**：`DockEngine` 是不可变状态机（模板几何、槽位、浮窗矩形、Z 序、吸附重排、最小化恢复、分屏比例），由 25 条单元测试覆盖；UI 层只负责把指针位置换算成比例并调用它。

---

## 界面截图

### 桌面端 · 深浅双主题（Windows 实机运行）

| 深色 · 左右并排 + Agent Hub（主 Agent / 子 Agent / 本机后端） | 浅色 · 默认工作台（双会话 + 文件改动聚合） |
| --- | --- |
| ![深色 Agent Hub](docs/assets/screenshot-dark-agents.png) | ![浅色主界面](docs/assets/screenshot-light-main.png) |

| 四宫格 · 3 场对话 + 真实 Git 窗口（读取本仓库改动） | 浮窗 · 右侧面板弹出成可拖拽窗口 |
| --- | --- |
| ![四宫格](docs/assets/screenshot-dark-quad.png) | ![浮窗](docs/assets/screenshot-dark-float.png) |

| 设置与关于（主题 / 布局 / 后端 / 工作区 / 快捷键） | 浏览器端 · WebAssembly（离线演示，同一套 UI） |
| --- | --- |
| ![设置](docs/assets/screenshot-dark-settings.png) | ![浏览器浅色](docs/assets/screenshot-browser-light.png) |

> 截图全部来自 v1.0.1 / v1.1.0 实机运行；演示会话内容、Token 与成本为 `DemoCatalog` 中内置的虚构演示数据（见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)）。真实 ACP 会话的数据全部来自本机 `opencode acp` 进程，不调用任何内置演示脚本。
>
> **设计取向**：界面按 [nutlope/hallmark](https://github.com/nutlope/hallmark) 的反「AI 味」清单收束为安静克制的桌面工具，并采用 Apple 系统 UI 风格配色：浅色 `#f5f5f7` / `#ffffff` 清透白面，深色 `#111112` / `#1c1c1e` 低眩光石墨，系统蓝 `#0071e3` / `#0a84ff` 只用于主按钮、选中态与焦点环；语义色克制，无渐变、无发光、无装饰性点阵，辅助文字 11px 以上，并补齐 `:focus-visible` 与 `prefers-reduced-motion` 降级。

### 交互速览

- **拖动标题栏**：浮窗自由移动；拖到舞台**左 / 右边缘**吸附半屏、**顶部**最大化、**四角 72px 区域**吸附四分之一（四宫格），拖动过程实时显示半透明落点预览。
- **从分屏拖出**：拖动已平铺窗口的标题栏超过 6px 即变回浮窗跟随指针；松手在空白处保持浮窗，在边缘则吸附。
- **分界线**：左右 / 上下 / 四宫格模板可拖动分界线调整比例（22%–78%）。
- **标签栏**：列出全部打开窗口（含最小化）；点×只关闭窗口视图，会话仍保留在左侧栏，再点即恢复。
- **最小化**：清空原格并进入标签胶囊；恢复时原格仍空则回到原位，否则以浮窗出现。
- **整理**：按可见窗口数一键套用最佳模板（1 单窗 / 2 左右 / 3 三列 / 4 四宫格）。
- **面板联动**：右侧 Changes（当前会话 Diff 聚合）、Git（真实 `git status --porcelain=v2` / `git diff` / `git log`）、Agent Hub、Token 用量；任一面板都可 `↗` 弹出为浮窗并参与吸附 / 分屏。
- **底部命令面板**：桌面端通过 PowerShell 在真实工作区执行命令并实时回流；自动刷新 Git。
- **设置对话框**：主题、模板、恢复默认布局、工作区切换（桌面端原生文件夹选择框）、后端管理与快捷键速查。

---

## 快速开始

**环境要求**：.NET SDK **10.0**（本次发布使用 `10.0.402` 实测；也可用 .NET 11 SDK）。Windows / macOS / Linux 均可运行桌面端。

```powershell
# 1. 克隆
git clone https://github.com/mrsealhh/awa-dock.git
cd awa-dock

# 2. 运行桌面端（Debug，默认带 F12 DevTools）
dotnet run --project src\AwaDock.Desktop\AwaDock.Desktop.csproj

# 3. 全部测试（628 条核心 + 242 条无头 UI 集成 = 870 条）
dotnet test AwaDock.slnx

# 4. 发布 NativeAOT 单文件（Windows x64，输出 artifacts\AwaDock.exe）
powershell -File scripts\release-desktop.ps1

# 5. 本地运行浏览器端（WebAssembly）
dotnet publish src\AwaDock.Browser\AwaDock.Browser.csproj -c Release -o artifacts\browser
# 用任意静态服务器托管 artifacts\browser\wwwroot（需 HTTPS 或 localhost；.br/.gz 由服务器按 Content-Encoding 返回，或直接读取未压缩副本）
python -m http.server 8080 --directory artifacts\browser\wwwroot
```

**已验证的启动参数**（桌面端与浏览器 URL 共用同一套解析）：

| 桌面端参数 | 浏览器查询参数 | 作用 |
| --- | --- | --- |
| `--dark` / `--light` | `?dark=1` / `?light=1` | 指定主题 |
| `--tool changes\|git\|agents\|usage` | `?tool=agents` | 打开右侧对应工具面板 |
| `--layout single\|cols2\|cols3\|quad\|rows2\|left-stack\|left-right-stack` | `?layout=quad` | 套用布局模板 |
| `--scene quad\|float\|terminal` | `?scene=quad` | 预设展示场景（四宫格 / 浮窗 / Git+终端） |
| `--active demo-auth\|demo-worktree\|demo-review` | `?active=demo-review` | 切换焦点会话 |
| `--size 1560x960` | —（用浏览器窗口尺寸） | 桌面窗口逻辑尺寸（默认 1400×840） |
| `--settings` / `--bottom` / `--no-right` / `--no-sidebar` | `?settings=1` / `?bottom=1` / `?panel=0` / `?sidebar=0` | 其它直达状态 |
| `--fresh` | `?fresh=1` | 忽略已保存偏好，以默认布局启动（截图 / 演示用） |

### 接入真实 Agent（桌面端）

1. 在终端确认 CLI 可用并已登录：`opencode --version`（OpenCode 原生支持 ACP：`opencode acp`）。
2. 启动 AwaDock，顶栏点工作区卡片 → 桌面端会弹出原生文件夹选择框，指向你的仓库（也可在「设置与关于 → 工作区」里切换）。
3. 新建会话时，在左侧「新会话后端」或输入框左下角后端芯片处选择 **OpenCode / Claude Code / Codex**（空会话可直接点芯片循环切换）。桌面端首次启动默认即 OpenCode；旧版保存的 Demo 偏好通过 `awadock.backend.v2` 迁移，不再把新会话锁在离线演示。
4. 输入任务并回车：AwaDock 启动 `opencode acp`，按 ACP 协议完成 `initialize → session/new（或 session/resume）→ session/prompt`，实时渲染 `session/update`；多轮续聊通过 `session/resume` 保持同一外部会话 id。

| 后端 | 传输与命令 | 解析 / 支持 |
| --- | --- | --- |
| **OpenCode** | **ACP**：`opencode acp`（JSON-RPC 2.0 over stdio） | `initialize` 能力协商；`session/new` / `session/resume`；流式 `agent_message_chunk` / `agent_thought_chunk`；`tool_call` / `tool_call_update`（含 Diff、命令、输出）；`session/request_permission` 自动应答；`usage_update` 费用与 prompt 响应 Token；`session_info_update` 标题；`opencode/session/child_update` 子 Agent 会话 |
| **Claude Code** | 检测到 `claude-agent-acp` / `claude-code-acp` 时走 **ACP**；否则回退 JSONL：`claude -p --output-format stream-json --verbose --permission-mode bypassPermissions [--resume <id>] "<prompt>"` | ACP 同左；回退通道解析 `system(init)` / `assistant(content)` / `user(tool_result)` / `result(usage,total_cost_usd)` |
| **Codex** | 检测到 `codex-acp` 时走 **ACP**；否则回退 JSONL：`codex exec --json --skip-git-repo-check "<prompt>"` | ACP 同左；回退通道解析 `thread.started` / `item.*` / `turn.completed(usage)` / `turn.failed` |

> 提示：模型与账号完全沿用各 CLI 自己的配置（`opencode` 的 provider、`claude` 的登录态、`codex` 的 `config.toml`），AwaDock 不保存任何密钥。若本机未安装该 CLI，输入框仍可用：会自动降级到离线演示脚本并在对话里提示。桌面端权限请求由聊天区授权卡片交互确认（无交互处理器的 `--agent-check` / 测试环境回退为自动允许）；设置 `AWADOCK_LEGACY_CLI=1` 可强制 OpenCode 回退旧 JSONL 通道。
>
> 无界面自检（验证进程启动 + 解析链路）：
> ```powershell
> .\artifacts\AwaDock.exe --agent-check opencode
> # 结果写入 %TEMP%\awadock-agent-check.log，退出码 0 表示收到事件且收到回复
> ```

---

## 功能总览

### 1. 窗口化工作台（`DockEngine` + AwAUI 指针事件）

- 主舞台模板：**单窗 / 左右分屏 / 上下分屏 / 三列 / 左一右二 / 左二右一 / 四宫格**（7 个顶栏按钮）。
- **不可变布局状态**：`DockState { Layout, ColSplit, RowSplit, Slots[], Windows[], ActiveId, Cascade }`；所有操作是纯函数并返回新快照（`Open / Focus / Close / ToggleMinimize / ToggleMaximize / Snap / Float / MoveFloating / ResizeFloating / ApplyLayout / ArrangeAll / SetSplit / Prune`），便于 State 通知、持久化与 25 条单元测试。
- 舞台窗口按格顺序排列；放不下的旧舞台成员会**保留原格矩形回落为浮窗**，不会丢窗口；最小化恢复优先回原格。
- 浮窗缩放 —— 拖右下角手柄调整大小（最小 26%×24%），拖动夹紧在舞台内；拖动时指针捕获在舞台元素上。
- 吸附判定：四角 72px 优先（四宫格对应象限）→ 左右 24px（半屏）→ 顶部 20px（最大化），拖拽中显示落点预览与文案。
- 布局持久化：`DockJson`（System.Text.Json 源生成，AOT 安全）写入 `Platform.Preferences`；启动时 `Normalize` 修复槽位长度、越界矩形与幽灵窗口。

### 2. 对话流与工具卡片

- Markdown 子集解析器 `MarkdownLite`（纯 C#、AOT 安全）：标题、段落、粗体 / 斜体 / 行内代码 / 链接、有序 / 无序列表、代码块、引用、表格、分隔线；支持流式追加（连续片段合并到同一气泡）。
- 工具统一展示 `ToolPresenter`：把各家工具名（`Edit` / `apply_patch` / `bash` / `Write` / `Task` / `Grep` / `TodoWrite` …）归一为 10 类，自动提取路径、命令、搜索词、子 Agent 任务提示，并从 `old_string/new_string`、`content`、`*** Begin Patch` 或 `file_change` 生成可渲染 Diff 与 `+N −M` 行数统计。
- `DiffView`：解析 Unified Diff 为带旧 / 新行号的列表，新增 / 删除 / Hunk / 文件头分色；工具卡片与 Changes 面板复用同一组件。
- 子 Agent：被识别为独立卡片（粉色渐变 + Bot 图标），展示任务提示、输出摘要、模型 / 次数 / Token / 耗时；同时在右侧 **Agent Hub** 聚合为主 Agent + 子 Agent 的状态卡片与本机后端列表。
- 用量：每个 `Usage` 事件累加输入 / 输出 / 缓存读写 / 推理 Token、成本与请求数；对话顶栏实时显示会话总 Token 与成本，`UsagePanel` 画占比条与会话排行。

### 3. 工具面板（右侧 Dock 或弹出浮窗）

| 面板 | 内容 | 数据来源 |
| --- | --- | --- |
| **文件改动 Changes** | 按文件聚合当前会话所有 `edit/write` 工具卡片：文件路径、增删行数、编辑次数、完整 Diff（点卡片折叠 / 展开，默认展开第一个） | `AppStore.CurrentChanges()` 从会话条目计算 |
| **Git 工作区 Git** | 当前分支与本地分支列表（切换 / 新建 / 过滤）、Worktree 列表（创建 / 移除 / 切换工作区）、porcelain v2 文件列表与 Diff 抽屉（hunk 级暂存 / 取消暂存）、带图前缀与 ref 标签的最近 40 条提交图（点击查看提交详情：文件统计 + patch）、提交 / 暂存 / Fetch / Pull / Push | 桌面端真实 `git` 命令；浏览器显示演示快照 |
| **扩展 Extensions** | MCP 服务器（本地 / 远程、启停、增删）、MCP 真实探测（逐个 / 探测全部，状态、耗时、工具清单与描述、失败重试）、Skills（发现 / 说明 / 正文预览）、Plugins（增删启停）、能力库（内置 / 自定义目录、搜索 / 类型过滤、按需下载安装 / 更新 / 卸载与进度）、配置路径、重载、错误与空状态 | `IExtensionsHost` + `IMcpProbeHost` + `ICapabilityLibraryHost`：桌面端原子读写 `opencode.json`、技能扫描、stdio / Streamable HTTP 探测、HTTPS 能力包下载与 SHA-256 校验；演示端内存样例与确定性模拟 |
| **工具索引 Tools** | 聚合内置能力 / MCP 工具 / Skills / Plugins；搜索与类型过滤、评分与匹配字段、固定 / 取消固定、预算步进、Markdown / JSON 能力清单预览与复制、`tool_search` 规格；避免一次性向 Agent 暴露全部工具 | `ToolHub` 纯索引 + `AppStore.ToolHub`（读取扩展与探测状态，固定项持久化 `awadock.toolhub.v1`） |
| **工作区文件 Files** | 文件列表与路径筛选、文本 / Markdown 预览、多标签编辑器（独立草稿、脏状态圆点、未保存关闭确认）、新建 / 重命名 / 删除、冲突横幅（重新加载 / 覆盖保存 / 继续编辑）、文本编辑保存（Ctrl+S）、栅格图片预览、二进制与 512 KB 预览截断 / 1 MB 编辑上限保护 | `IHostServices` 读取 + `IWorkspaceWriteHost` / `IWorkspaceMediaHost` + `IWorkspaceOpsHost`（版本校验写入、创建、重命名、删除） |
| **Time Travel** | 每回合快照（文件数 / 体积 / 时间）、选择快照看文件级差异预览、恢复代码 / 恢复对话 / 全部恢复、恢复前自动备份、手动快照与刷新 | `ITimeTravelHost`：桌面端落盘快照与备份，演示端内存快照 |
| **Agent Hub** | 主 Agent 卡片（生命周期状态、模型、工具次数、请求数、输入 / 输出 Token、耗时）+ 子 Agent 卡片 + 本机后端可用性与「设为默认」 | 会话状态 + `IHostServices.DetectBackends()` |
| **Token 用量** | 当前会话总览（Token / 请求 / 耗时 / 成本）、五类 Token 占比堆叠条与列表、全部会话 Token 排行 | 事件累计的 `SessionUsage` |
| **终端 / 诊断日志** | 终端：暗色输出、快捷命令、历史、实时执行；诊断日志：级别 / 来源 / 搜索过滤、通知开关、清空、Markdown / JSON 导出预览 | 桌面端 PowerShell；诊断日志来自 `AppStore.Diagnostics` 事件记录 |

### 4. 其它产品细节

- **后端探测**：桌面端扫描 `PATH` 中的 `opencode / claude / codex`（`.exe/.cmd/.bat/.ps1`）；不可用的后端起会话时自动回退 Demo 并明确提示。
- **工作区**：顶栏卡片 / 设置弹窗切换；桌面端调用 `Platform.Files.PickFolderAsync` 原生对话框，浏览器提示使用演示工作区。
- **设置与关于**：双主题预览卡、语言切换（简体中文 / English，实时生效并持久化）、布局模板网格、恢复默认布局、工作区、后端列表、「模型与账户」区（供应商预设、账户管理、按角色默认模型、应用到当前会话）、快捷键说明、GitHub / 在线试玩 / AwAUI 官网链接、AI 工具声明。
- **多语言**：`Localization` 328 条中英词条覆盖外壳 / 标题栏 / 布局 / 侧栏 / 命令面板 / 会话对话框 / 设置弹窗，默认 zh-CN 文案与此前完全一致，设置或偏好可切换 en-US；其余面板词条待下一阶段接入同一词条表。
- **审核加固**：独立审核覆盖 ACP、Time Travel、更新、Git、模型配置、诊断脱敏等模块，修复 12 项问题并补 29 条 Core + 4 条 UI 回归测试；详细报告见 `C:\Users\Administrator\Desktop\AICoding\awa-dock\audit-v1.6.0.md`（本地生成，不在仓库内）。
- **系统通知**：Agent 回合完成 / 出错时触发桌面气泡通知（Windows PowerShell `NotifyIcon`，隐藏窗口、4 秒超时、失败安全降级），通知开关写入 `awadock.notify.enabled.v1`；演示宿主记录内存通知。
- **会话操作与全局搜索**：侧栏会话行 `⋯` 菜单与命令面板可重命名 / 归档 / 导出 / 删除；导出弹窗支持 Markdown / JSON 切换与复制；`Ctrl+K` 全局搜索会同时检索标题、消息与工具输出并跳转到命中会话；命令面板覆盖全部布局、面板、主题、刷新与当前会话操作。
- **Toast 轻提示与自动消失**；`Dispose` 时取消所有运行中的 CLI 进程并持久化偏好。
- **头等无障碍基础**：所有可点击 `role="button" tabindex="0"` + `aria-label` / `title`，便于后续键盘与读屏扩展。

---

## 架构

```
┌────────────────────────────── AwaDock.Core（纯 C#，无 UI / 无第三方依赖，628 单测）──────────────────────────────┐
│ DockEngine / DockState / DockJson      MarkdownLite       DiffUtil       GitCatalog / GitCommands / GitPatch      │
│ AgentEventParser（OpenCode · Claude · Codex）   ToolPresenter   DemoCatalog   Localization（1014 条 zh-CN / en-US）│
│ SessionExport / SessionSearch   TimeTravel   WorkspaceFiles/Operations   ModelProfiles   ExtensionsCatalog/McpProtocol │
│ CapabilityLibrary（目录 / 校验 / 安装计划）   ToolHub（搜索 / 预算 / 清单）   DiagnosticsLog   UpdateLogic           │
└───────────────────────────────────────────────────────────────────────────────────────────────────────────────┘
                    ▲ 被 UI 与宿主共同引用
┌────────────────────────────── AwaDock（共享 UI 核心，.awaui + CSS，AOT 安全）──────────────────────────────┐
│ AppStore（State<T> 响应式仓库：Dock / Sessions / Git / Terminal / Time Travel / 文件 / 模型与账户 / 扩展 / 诊断 / 偏好） IHostServices │
│ MainView.awaui（顶栏·侧栏·标签·舞台·浮窗·吸附预览·分屏线·右栏·终端·设置·命令面板）  MainView.awaui.cs（拖拽/吸附/分栏/快捷键）│
│ ChatPane · TimeTravelPanel · MarkdownView · DiffView · GitPanel · ChangesPanel · AgentsPanel · FilesPanel · ExtensionsPanel │
│ ToolHubPanel · ProfilesPanel · DiagnosticsPanel · TerminalPanel · CommandPalette · SessionDialogs · SessionRow · Styles │
└───────────────────────────────────────────────────────────────────────────────────────────────────────────────┘
        ▲                                                    ▲
┌───────┴──────────────────────┐              ┌───────────────┴─────────────────────────┐
│ AwaDock.Desktop（NativeAOT）  │              │ AwaDock.Browser（WebAssembly）           │
│ DesktopHostServices：         │              │ DemoHostServices：离线演示、无进程         │
│ · PowerShell 启动 CLI / 命令  │              │ 与桌面端共用全部页面 / 状态 / 样式          │
│ · JSONL 逐行解析回调           │              │                                        │
│ · 原生文件夹选择 / 打开链接     │              │                                        │
└──────────────────────────────┘              └────────────────────────────────────────┘
```

**项目结构**

```
awa-dock/
├─ src/
│  ├─ AwaDock.Core/        DockEngine · AgentModels · AgentParsers · DiffUtil · MarkdownLite · GitCatalog/GitCommands/GitPatch · SessionExport/SessionSearch · TimeTravel · WorkspaceFiles/Operations · ModelProfiles · ExtensionsCatalog/McpProtocol/CapabilityLibrary · ToolHub · DiagnosticsLog · Localization · DemoCatalog
│  ├─ AwaDock/             共享 UI：Pages / Components / Stores / Services / Styles（AwaDock.csproj）
│  ├─ AwaDock.Desktop/     桌面宿主：Program（含 --agent-check 自检）+ DesktopHostServices（编辑器/文件操作/Time Travel/扩展/MCP 探测/能力库下载/通知 partial）+ 内嵌中文字体
│  └─ AwaDock.Browser/     WebAssembly 宿主：Program + wwwroot（index.html / main.js / 图标 / 字体）
├─ tests/
│  ├─ AwaDock.CoreTests/   628 条：布局 / 解析 / 导出搜索 / Git / 文件读写与操作 / Time Travel / 模型账户 / 扩展与 MCP / 能力库 / 工具索引 / 诊断日志 / 本地化 / 审核回归
│  └─ AwaDock.Tests/       242 条 AwAUI.Headless 集成测试（真实挂载 MainView，模拟点击与输入）
├─ scripts/                release-desktop.ps1（NativeAOT）· deploy-browser.ps1（gh-pages）
├─ tools/                  make_icon.py · screenshot-desktop.ps1 · ui-drag-test.ps1
├─ docs/assets/            界面截图与图标
├─ assets/                 app.ico / icon.png
├─ LICENSE · THIRD-PARTY-NOTICES.md · CHANGELOG.md
```

### AwAUI 特性运用

- **纯 C# `.awaui` 单文件组件**：全部组件 / 页面均为 `.awaui`，`AwAUIMarkupBuiltInNamespaces=none`；不使用 XAML / 任何 WebView 套壳；`AwAUI.Markup` 构建期 Roslyn 源生成。
- **Shadcn + Tailwind v4 基础**：`AwAUI.Shadcn` / `AwAUI.Tailwind` 注册主题；`Styles/app.css` 自定义设计令牌与全量组件样式（未依赖任何外部 CSS 框架运行时）。
- **细粒度响应式**：`State<T>` / `State<T>.Update` 承载布局、逐会话条目流、用量、Git、终端输出与偏好；`Reactive.Effect` 驱动对话自动滚底；`Ref<Element>` + `GetBoundingClientRect` 完成指针坐标 → 归一化布局换算。
- **原生指针交互**：`@onpointerdown/@onpointermove/@onpointerup/@onpointercancel`、`PointerId` 指针捕获、`KeyEvent`（Enter / Shift+Enter 发送与换行）、`InputEvent`。
- **平台服务**：`Platform.Preferences` 持久化、`Platform.Files.PickFolderAsync`、`Platform.Launcher.LaunchUriAsync`；桌面 / 浏览器仅在宿主层注入差异。
- **AwAUI.Headless 集成测试**：`UIRoot.Mount(MainView)` + `Input.DispatchClick` 覆盖 242 个真实交互场景（含能力库安装 / 卸载、工具索引搜索 / 固定 / 清单、面板中英切换、多标签编辑 / 文件操作 / 冲突、MCP 真实探测、审核回归、编辑保存、Time Travel 恢复、Git 分支 / Worktree / 提交图 / hunk 暂存 / 提交详情、会话操作与命令面板、模型与账户中心、扩展中心、诊断日志与通知）；`AwAUI.DevTools` 仅在 Debug 引用，AOT Release 自动裁剪。
- **NativeAOT + WASM 双头**：同一 UI 核心，桌面端 NativeAOT 单文件（大小见 Release 资产，约 23 MB）；浏览器端 WebAssembly 离线运行（含完整中文字体）。

---

## 测试与质量

```powershell
dotnet test AwaDock.slnx
```

- `AwaDock.CoreTests`：**628 passed** — 布局 / 吸附 / 浮窗 / JSON 持久化；OpenCode / Claude / Codex 事件解析与 `ToolPresenter`；`DiffUtil` / `MarkdownLite` / `GitCatalog` / `DemoCatalog`；Git 分支 / Worktree / 提交图与 hunk 补丁构造、提交详情解析；会话导出与搜索；文件读写 / 操作校验与图片检测；Time Travel 快照模型 / 差异 / JSON 往返；模型与账户档案 / ACP 映射 / 持久化；扩展配置解析、技能解析、MCP 协议与 SSE 解析；能力库目录校验 / 安装计划 / 卸载安全；工具索引搜索评分 / 预算 / 清单；诊断日志过滤 / 脱敏 / 导出；本地化词条一致性与面板键；安全审核回归。
- `AwaDock.Tests`：**242 passed** — 真实挂载 `MainView` 的 AwAUI.Headless 交互测试：原有工作台、ACP 配置、权限审批、持久化、Git 操作之外，涵盖会话管理 / 搜索 / 命令面板、文件编辑保存 / 脏确认 / 图片预览、多标签与文件操作 / 冲突处理、分支 / Worktree / 提交图、hunk 级暂存与提交详情、Time Travel、模型与账户中心、扩展中心与 MCP 探测、能力库安装卸载（6）、工具索引（7）、诊断日志与通知、中英文切换（9）与面板本地化（5）、审核回归等。
- 实机验证：桌面 Debug / NativeAOT Release 启动截图；真实 `opencode` CLI 流式调用（见上）；浏览器 WebAssembly 无头 Chrome 截图；真实鼠标点击 + 拖拽吸附（`tools/ui-drag-test.ps1`）。

**已知限制**

- Codex 的 `file_change` / Claude 的 `Edit` 等没有内联 Diff 文本的后端：`ToolPresenter` 会从 `old_string/new_string` 或补丁文本合成展示用 Diff；对特殊工具的字段映射可能需按实际版本微调。
- Claude Code / Codex 的可用性取决于本机 CLI 登录与配额；演示环境仅在 OpenCode 上完成了端到端实测。
- 文件预览支持文本 / Markdown 与常见栅格图片；PDF / Office / 音视频查看仍待补齐；Time Travel 对超大 / 超过 256 KB 的单文件只跳过不捕获（不会误覆盖未能捕获的文件）。
- 模型账户中心不保存 OAuth 令牌或明文 API Key，OAuth / CLI 登录仍沿用本机 CLI 自身凭据；应用模型配置到真实 ACP 会话依赖该会话已返回匹配的 `configOptions`，否则只更新会话显示并提示。
- 扩展中心只编辑工作区 `opencode.json` 与展示 Skills；MCP 探测会临时启动本地进程或请求远程 URL 以读取 `tools/list`，但 AwaDock 不会常驻托管 MCP 进程，真实挂载仍由 CLI 在下次会话 / 重启时读取；远程 MCP 目前仅支持静态 headers + 环境变量展开，不支持 OAuth / 自动重定向 / resources / prompts。
- 多标签草稿仅保存在当前会话内（不跨重启持久化）；重命名 / 删除为直接文件操作（无回收站 / 撤销），保存与重命名 / 删除/关闭互斥；冲突检测依赖宿主 `IWorkspaceOpsHost`（桌面与演示端支持，旧式 fake 宿主退化为非版本写入）。
- 能力库下载仅接受 HTTPS 目录 / 下载地址并强制 SHA-256 校验（内置离线目录的能力包为内联内容，无需网络）；不执行任何脚本，只安装 MCP / Skill / Plugin 声明；桌面宿主首次需用户自行配置可信目录 URL，不提供官方在线仓库；能力包更新需先卸载或覆盖版本比较通过。
- 工具索引基于当前会话已探测到的 MCP 工具与扩展快照，工作区切换后需手动刷新/重开面板；清单为导出文本（Markdown / JSON / `tool_search` 规格），尚未由 AwaDock 自身拦截模型请求或代理实际工具调用。
- 多语言已覆盖外壳、设置与全部既有面板及主要 Toast，但 Core 生成的校验错误 / Git 结果摘要 / 诊断导出文本，以及 v1.8 新增的能力库与工具索引面板仍以中文为主。
- 桌面系统通知仅实现 Windows 气泡通知（依赖 PowerShell + WinForms）；非 Windows 平台会安全跳过并记录日志。
- 不提供终端 PTY 全交互（vim / top 等），命令面板是「执行并收集输出」模式；浏览器端仍为离线演示模式，不连接本地 CLI。

**路线图（下一阶段）**

- 将 Tool Hub 清单接入真实 Agent 调用链（本地 MCP tool_search 网关 / 代理调用与按需加载），补充能力库远程目录签名与可信源管理。
- 完整编辑器增强（PDF / Office / 音视频预览、保存全部 / 快捷键、文件夹操作与撤销）、内置浏览器、SSH / WSL 远程工作区。
- 完成剩余 Core 生成文案与新增面板的英文化；操作系统原生独立多窗口、移动端访问、更多 Agent 后端适配器。
- OAuth 账户流程与密钥安全存储、MCP resources/prompts 与 OAuth 探测、诊断日志高熵密钥识别。

---

## 24 小时开发记录与 AI 工具声明

- **开发时间**：2026-12-23 深夜 ~ 2026-12-24 凌晨（AwAUI 24 小时 AI 造物赛窗口内），仓库于活动开始后新建；前 10 小时内的提交记录见 GitHub 历史。
- **AI 工具**：本项目在 **opencode（v2.6.6）+ DeepSeek V4.1** 的辅助下完成（需求拆解、架构设计、C#/`.awaui`/CSS 编写、测试、截图脚本、README 均由 AI 编程助手生成并经人工指令驱动与结果验收）。本机 OpenCode CLI 亦作为 Core 解析器的真实对照数据源。
- **原创说明**：AwaDock 是全新原创项目，不是现有仓库的换皮 / Fork / 套壳；交互灵感来自 OMP Studio（见下），未复制其代码、资源或示例。项目内的图标为手写 SVG 路径，演示会话与数据为虚构，无任何真实密钥或账号信息。

## 第三方依赖与许可声明

| 组件 | 版本 | 用途 | 许可 |
| --- | --- | --- | --- |
| **AwAUI**（`AwAUI`、`AwAUI.Markup`、`AwAUI.Shadcn`、`AwAUI.Tailwind`、`AwAUI.Icons.Lucide`、`AwAUI.Desktop.App`、`AwAUI.Browser.App`、`AwAUI.Headless`、`AwAUI.DevTools`） | 0.3.8 | 纯 C# UI 引擎、Markup 编译器、设计令牌、无头测试、DevTools | MIT |
| **Noto Sans SC Medium**（GB2312 常用字子集） | — | 桌面端内嵌 + 浏览器端字体，中文小字号清晰一致 | SIL OFL 1.1 |
| **xUnit / Microsoft.NET.Test.Sdk** | 2.9.3 / 18.13.0 | 测试（仅开发期） | Apache-2.0 / MIT |

- 设计灵感与致敬：**[OMP Studio](https://github.com/the-snowpear/omp-studio)**（MIT，the-snowpear）—— 窗口化工作台、浮窗吸附与标签胶囊的概念来源；AwaDock 的所有代码与视觉均为独立实现。详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
- 外部 CLI（OpenCode / Claude Code / Codex）仅由用户在桌面端本机调用，AwaDock 不包含或重新分发其二进制与凭据，相关商标归各自权利人所有。

## 许可证

[MIT](LICENSE) © 2026 mrsealhh
