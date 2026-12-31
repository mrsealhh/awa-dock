<p align="center">
  <img src="docs/assets/icon.png" width="104" alt="AwaDock 图标" />
</p>

<h1 align="center">AwaDock</h1>

<p align="center">
  <b>本地优先的多 Agent AI 编程工作台</b><br/>
  把 OpenCode / Claude Code / Codex 的会话装进同一张可自由摆放的桌面工作台：<br/>
  多窗口并排、实时 Diff、Git 操作、工作区文件与时间线回退，都在一个窗口里完成。
</p>

<p align="center">
  <a href="README.md"><b>简体中文</b></a> | <a href="README.en.md"><b>English</b></a>
</p>

<p align="center">
  <img alt=".NET" src="https://img.shields.io/badge/.NET-10%20%2F%20C%23-512bd4?style=flat-square" />
  <img alt="AwAUI" src="https://img.shields.io/badge/AwAUI-0.3.8-1b6fc9?style=flat-square" />
  <img alt="platform" src="https://img.shields.io/badge/platform-Desktop%20%7C%20WebAssembly-0f766e?style=flat-square" />
  <img alt="tests" src="https://img.shields.io/badge/tests-1174%20core%20%2B%20618%20headless%20UI-22a06b?style=flat-square" />
  <img alt="ACP" src="https://img.shields.io/badge/ACP-v1%20stdio%20JSON--RPC-1f6b52?style=flat-square" />
  <img alt="NativeAOT" src="https://img.shields.io/badge/NativeAOT-~22%20MB-d97706?style=flat-square" />
  <img alt="license" src="https://img.shields.io/badge/license-MIT-f0a24a?style=flat-square" />
</p>

> **Windows 便携版（NativeAOT 单文件，约 22 MB，免安装）**：<https://github.com/mrsealhh/awa-dock/releases/latest/download/AwaDock.exe><br/>
> **产品首页（Windows 便携版、特性与截图）**：<https://mrsealhh.github.io/awa-dock/><br/>
> **在线演示（浏览器 WebAssembly 离线演示，免安装）**：<https://mrsealhh.github.io/awa-dock/app/><br/>
> **Agent Hub 深色演示直达**：<https://mrsealhh.github.io/awa-dock/app/?dark=1&tool=agents&fresh=1><br/>
> 当前版本：**v3.0.4** · [更新记录](CHANGELOG.md)

![AwaDock 桌面端 · 浅色主界面](docs/assets/screenshot-light-main.png)

---

## 为什么选择 AwaDock

AwaDock 面向同时使用多个 AI 编程 Agent 的开发者。它不替代 Agent CLI，也不接管模型账号，而是把本机 Agent 的输出、工具调用、权限请求和代码改动收进一个可自由编排的桌面工作台。

| 常见问题 | AwaDock 的做法 |
| --- | --- |
| 同时跑两三个 AI 任务，只能在多个终端窗口间来回切换 | **窗口化工作台**：每场会话一个窗口，支持任意嵌套分割树停靠（拖到目标窗口上/下/左/右/中出现实时停靠引导并自动分割）、7 种布局模板、浮窗与边缘吸附、分屏比例拖动 |
| 终端输出一闪而过，工具结果和 Diff 难以回看 | **结构化对话流**：思考过程、Markdown 回答、工具卡片、Unified Diff、Token 用量与子 Agent 会话统一渲染，并实时流式更新 |
| 各家 Agent 事件格式不同，缺少统一视图 | **真实 ACP 客户端**：默认直连本机 `opencode acp`，检测到 Claude Code / Codex 的 ACP 适配器时自动切换，否则使用内置 JSONL 解析回退 |
| 担心代码、密钥或对话被上传到第三方服务 | **本地优先**：桌面端只通过本机 CLI 执行，凭据沿用各 CLI 自身登录态；可选 API Key 仅安全保存在系统凭据管理器且不保存明文、不上传代码；浏览器端是离线演示 |
| 改坏了代码或对话跑偏后难以回退 | **Time Travel 回合快照**：每轮结束自动保存工作区快照，按文件查看差异，支持恢复代码、恢复对话或全部恢复，恢复前自动备份 |
| 工具越接越多，一次性全部塞给模型既臃肿又影响效果 | **能力库 + 工具索引**：按需安装 MCP / Skills / Plugins 能力包；Tool Hub 聚合已探测工具，在预算内固定激活并导出能力清单与 `tool_search` 规格 |
| 提交代码、看分支 / worktree / hunk 差异仍要切回终端 | **内置 Git 面板**：分支切换与新建、worktree 管理、提交图、文件级 hunk 暂存、提交详情、Fetch / Pull / Push 与提交说明输入 |

---

## 核心能力

### 窗口化工作台

- **任意分割树停靠**：拖动已停靠或浮动窗口经过目标窗口时，实时显示上 / 下 / 左 / 右 / 中五方向停靠引导与半透明落点预览；松手直接按落点分割（支持横向 / 纵向任意嵌套、每层比例调整），无需先选模板。
- **从侧栏直接拖拽会话**：把未打开或已打开（含最小化 / 浮窗）的会话行拖到舞台的五向落点即可打开、恢复并分割，拖拽标签随指针显示标题 / 项目 / 状态；会话右键菜单同样提供左 / 右 / 上 / 下分屏与作为浮窗打开。
- 7 种主舞台布局模板，顶栏一键套用；按可见窗口数一键「整理」出最佳布局。
- 会话窗口可拖动、缩放、最小化、弹出为浮窗；拖到左/右边缘吸附半屏，拖到顶部最大化，拖到四角 72px 区域吸附四分之一屏；分割树与旧模板布局均按项目持久化恢复。
- 布局支持 20 步撤销 / 重做（`Ctrl+Z` / `Ctrl+Shift+Z` / `Ctrl+Y`、顶栏按钮与命令面板）；拖动中按 `Esc` 取消回滚；分隔线双击恢复默认比例。
- 拖动已平铺窗口的标题栏即可脱离分屏变成浮窗；分界线可拖动调节比例（22%–78%）。
- 标签栏列出全部已打开窗口（含最小化窗口）；关闭窗口视图不会删除会话，可从侧栏重新打开。
- 键盘可 `Ctrl+Tab` / `Ctrl+Shift+Tab` 循环切换可见舞台窗口、`Alt+1..9` 直达第 N 个窗口；切换不写入布局撤销历史。
- 右侧 Changes / Git / Files / Extensions / Tools / Agent Hub / Token 用量面板与当前焦点会话联动，也可弹出为浮窗参与布局。
- 布局、主题、面板状态、工作区、会话历史与窗口位置自动持久化，重启后恢复。

### 真实 ACP Agent 与会话控制

- 内置 ACP（Agent Client Protocol v1）stdio 客户端，JSON-RPC 2.0；桌面端默认以 `opencode acp` 连接 OpenCode。
- 处理 `initialize`、`session/new`、`session/resume`、`session/prompt`、`session/cancel` 与 `session/update`；流式呈现思考、文本、工具调用、Diff、Token 与费用。
- 会话续聊通过 `session/resume` 保持同一外部会话；重启后可恢复历史会话并继续对话。桌面端按会话复用存活 ACP 连接（默认 3 条上限 / 90 秒空闲 / LRU 淘汰，活跃连接保护），取消宽限保留连接，断线自动重建并 `session/resume`。
- 输入框上方提供模型 / 思考强度 / 模式配置芯片，通过 `session/set_config_option` 实时切换并持久化；ACP `available_commands_update` 驱动 `/` 斜杠命令按钮与过滤建议，并与内置 `/model`、`/session`、`/retry`、`/reconnect` 等命令统一合并、去重与参数补全。
- 交互式权限审批：`session/request_permission` 以授权卡片展示工具标题、类型、命令/路径/Diff 摘要与选项（允许一次 / 总是允许 / 拒绝）；停止生成会取消挂起请求。仅在无交互处理器的 `--agent-check` / 无头环境回退为自动允许。
- 子 Agent 跟踪：监听 OpenCode 的 `opencode/session/child_update`，把子会话的状态、思考、工具调用与输出聚合为子 Agent 卡片，并在 Agent Hub 展示。
- Claude Code / Codex：检测到 `claude-agent-acp` / `claude-code-acp` / `codex-acp` 适配器时按 ACP 启动；否则回退 `claude -p --output-format stream-json` / `codex exec --json` 一次性 JSONL 通道。设置 `AWADOCK_LEGACY_CLI=1` 可强制 OpenCode 回退旧 JSONL 通道。
- 桌面端与浏览器端一致的离线演示后端：未安装任何 CLI 也能体验完整流式工作流；两端共用同一套 UI 与状态。

### 对话流与 Diff

- 纯 C# Markdown 子集解析器：标题、段落、粗体/斜体、行内代码、链接、有序/无序列表、代码块、引用、表格、分隔线，支持流式追加。
- 工具调用统一归一为卡片：自动提取路径、命令、搜索词、子 Agent 任务提示，并从 `old_string/new_string`、`content`、补丁文本或 `file_change` 合成展示用 Diff 与 `+N −M` 统计。
- Unified Diff 视图带旧/新行号与新增、删除、Hunk、文件头分色；对话卡片与右侧 Changes 面板复用同一组件。
- 实时累计输入/输出/缓存/推理 Token、成本与请求数；对话顶栏显示会话总用量，Usage 面板展示占比与会话排行。

### Time Travel 回合快照

- 每轮对话结束自动创建快照，也可手动创建；每场会话最多保留 30 个快照。
- 桌面端将工作区快照与索引落盘到 `%LOCALAPPDATA%\AwaDock\time-travel`；采集上限为 300 个文件、单文件 256 KB、单次总量 8 MB，超限文件跳过而不误覆盖。
- 按文件展示新增 / 修改 / 删除与行级差异预览；支持「恢复代码 / 恢复对话 / 全部恢复」。
- 恢复前自动写出备份；恢复代码使用临时文件 + 原子替换写回；运行中的会话拒绝恢复，恢复对话会截断到对应回合并清理挂起的权限请求与外部会话 id。
- 浏览器演示端提供内存快照与能力提示。

### 工作区文件与多标签编辑器

- 工作区文件面板以可折叠目录树呈现项目文件（忽略 `.git`、`bin`、`obj`、`node_modules` 等目录），支持目录展开 / 折叠、全部展开 / 折叠、路径筛选自动展开命中父目录、文本 / Markdown 预览、常见栅格图片内联预览，以及 DOCX / XLSX / PPTX 文本、PDF 元数据与文本层、音频 / 视频容器信息预览（纯 C# 解析，只读不执行宏）。
- 多标签编辑：独立草稿、脏状态圆点、未保存关闭确认；支持新建、重命名、删除文件，以及新建文件夹、重命名目录与带确认的递归删除目录；目录操作同步清理 / 更新打开标签、选中项、预览、草稿与展开状态，并拒绝路径穿越、符号链接 / 重解析点逃逸、保留名与非法字符。
- 文件移动：目录树支持拖拽文件 / 文件夹到目标目录行或根目录放置区（拖拽标签、目标高亮、`Esc` / `pointercancel` / 失焦取消、拖拽后不误触点击），行操作「移动到…」提供可筛选的内联目标目录选择器；移动后同步文件列表、标签路径、草稿、预览、展开/选中目录，拒绝移入自身/后代、目标冲突、忽略目录、保留名、重解析点/符号链接逃逸，失败无半更新。
- 文件树加速：Store 缓存目录树与可见行（筛选/展开/文件变更精准失效，重复读取复用实例），桌面宿主用 `DirectoryInfo.EnumerateFileSystemInfos` 单次扫描并跳过常见依赖/缓存目录（`.venv` / `__pycache__` / `vendor` / `Pods` / `coverage` 等），文件内容单次有界读取（512 KB）；点击文件立即显示选中 loading 标签再异步填充预览，大文本行号/元信息扫描缓存。
- 编辑器生产力：内联查找 / 替换栏（匹配计数、循环上 / 下一个、大小写与全词匹配、替换当前 / 全部替换并保留原行尾）与逐标签独立的撤销 / 重做历史（60 步 / 2 MB 有界、切换标签保留、外部重载或关闭重置）；支持 `Ctrl+F` / `Ctrl+H` / `Ctrl+Z` / `Ctrl+Y` / `Ctrl+Shift+Z` 与既有 `Ctrl+S` / `Ctrl+Shift+S` 快捷键。
- 保存前做内容版本校验；外部已修改时弹出冲突横幅，可选择重新加载磁盘版本、覆盖保存或继续编辑。
- 路径复用工作区越界校验（拒绝 `..` 与绝对路径）；1 MB 编辑上限、2 MB 图片上限、512 KB 预览截断与二进制保护。
- 桌面端原子写回 UTF-8 无 BOM 文本；浏览器演示端在内存中保存并即时反映到文件列表与预览。

### Git 工作流

- 展示当前分支、本地分支列表与过滤，支持切换与新建分支。
- Worktree 列表、创建、移除与一键切换当前工作区；分支名与 worktree 路径在 Core 侧校验，拒绝选项注入与非法输入。
- 提交图带图形前缀与 ref 标签；点击提交查看文件统计与 patch 预览。
- 文件级 Diff 抽屉支持 hunk 级「暂存此块 / 取消暂存此块」；暂存、全部暂存 / 取消暂存、提交说明输入与提交、Fetch、Pull（仅快进）、Push、刷新。
- 忙碌状态、结果摘要与失败提示完整呈现；浏览器演示端保持只读快照。

### 模型与账户中心

- 内置 OpenCode / Claude Code / Codex / Anthropic / OpenAI / DeepSeek / Ollama / 自定义供应商预设。
- 账户支持 CLI 登录 / OAuth / 环境变量引用 / API Key（安全保存）：API Key 通过系统凭据保险库保存并只记录引用元数据，偏好文件、Toast、日志与诊断包均不含明文；支持清除已保存密钥、校验凭据与删除账户时同步清理（非 Windows 平台明确提示不支持）。
- 按主对话 / 规划 / 子 Agent / 提交角色维护模型配置（模型 / 思考强度 / 模式），一键应用到当前 ACP 会话并持久化到 `awadock.profiles.v1`。
- 账户引用守卫防止删除仍被档案引用的账户；应用配置到真实 ACP 会话依赖该会话返回匹配的 `configOptions`，否则更新显示并提示。

### 扩展中心、MCP 探测与能力库

- **MCP 服务器**：管理本地 / 远程 MCP 配置的启停、增删，原子写回 `opencode.json`，保留 `$schema` 与未知字段；配置由 CLI 在下次会话或重启时读取，AwaDock 不常驻托管 MCP 进程。
- **MCP 真实探测**：逐个或「探测全部」，本地 stdio 启动（无 shell 包装、环境变量展开、6 秒超时、进程树清理）或远程 Streamable HTTP（JSON / SSE、会话头、2 MB 上限）执行 `initialize → tools/list → resources/list → prompts/list`（按服务器 capabilities 声明按需调用），展示状态、耗时、工具 / 资源 / 提示数量、服务器说明与可展开明细；部分列表失败作为非致命提示保留。
- **Skills 与 Plugins**：自动发现工作区与全局技能、预览正文；管理插件启停与增删。
- **能力库**：从内置离线目录或自定义 HTTPS 目录按需下载安装 MCP / Skills / Plugins / Bundle 能力包（内置 7 个离线能力包）；下载强制 SHA-256 校验，目录 ≤1 MB、能力包 ≤2 MB、文件 ≤1 MB、每包 ≤16 文件、目录 ≤200 包；写入失败回滚文件、`opencode.json` 与安装清单；安装记录写入 `<workspace>/.awadock/capabilities.json`。
- **可信源**：支持 ECDSA P-256 / RSA-PSS 目录签名校验与公钥指纹管理；未签名或未知密钥目录会显示警告并在安装前要求确认信任，签名被篡改的目录直接拒绝加载；已安装能力显示目录版本更新提示。

### 工具索引（Tool Hub）

- 聚合内置本地能力、已探测 MCP 工具、Skills 与 Plugins（去重，最多 500 条，描述裁剪与脱敏）。
- 搜索排序：分隔符 / 驼峰感知分词，名称精确 / 前缀 / 子串 / 来源 / 标签 / 描述分层评分，支持中文子串匹配与确定性排序。
- 预算控制：固定工具受预算限制（默认 12，范围 1–50，持久化 `awadock.toolhub.v1`）。
- 导出 Markdown / JSON 能力清单与 OpenAI 风格 `tool_search` 工具规格，用于按需接入 Agent 工具集。
- **工作区接入**：一键把固定工具写入工作区 `.awadock/toolhub/manifest.json`、`tool-search-spec.json` 与 `.opencode/skills/awa-tool-search/SKILL.md`（原子写入、路径 / 重解析点校验、失败回滚、状态检测 / 需要更新提示、一键移除），让本地 Agent 可发现固定工具并按 `tool_search` 指引按需加载。
- **本地 MCP 工具网关**：`AwaDock.exe tool-gateway --workspace <path>` 以 MCP stdio（JSON-RPC 2.0）只暴露一个 `tool_search` 元工具，Agent 通过 `tools/call` 按需检索固定工具；面板提供启动命令、可合并进 `opencode.json` 的 `mcp.awadock-tool-gateway` 配置说明与复制按钮。

### 多项目整合

- 标题栏项目切换器与 `ProjectHub`：固定 / 最近项目、当前标识、缺失目录提示、添加本地文件夹、内联重命名、移除项目（不删除文件与会话）、打开项目文件夹与一键切回最近项目。
- `ProjectRegistry` 持久化 `awadock.projects.v1`；打开项目自动切换工作区并刷新 Git / 文件 / 扩展 / 能力库缓存，恢复该项目上次会话或新建会话；侧栏按项目分组展示所有项目会话，支持按项目新建会话。
- 侧栏会话组织：快速筛选输入支持多 token（标题 / 项目名与路径 / 后端 / 中英文状态 / 归档状态，AND 且不区分大小写）、命中计数、清除按钮与无匹配空态；会话右键可置顶 / 取消置顶（`awadock.sidebar.pins.v1`，组内置顶优先并显示星标）；项目分组可折叠 / 展开并显示数量 badge（`awadock.sidebar.collapsed.v1`），筛选时命中的折叠分组自动展开但不改写持久状态。

### 交互式终端与快速打开

- 桌面端持久 PowerShell 交互终端：逐行发送、实时输出、历史上下键、Ctrl+C 中断、Ctrl+L 清屏、当前目录与连接状态、停止/清屏按钮与进程树清理；Ctrl+反引号快捷键聚焦终端。
- `Ctrl+P` 工作区快速打开（路径模糊匹配、已打开/最近文件优先）与全文内容搜索：忽略二进制与忽略目录、限制大小/结果、可取消，Enter 打开文件或跳转到命中行并高亮定位。

### 首次启动引导

- 首次启动三步引导：选择或添加项目文件夹、检测本机 OpenCode / Claude Code / Codex CLI、开始第一场会话；支持稍后跳过、设置页重新打开与 `--skip-onboarding`。
- 缺失项目可在 ProjectHub / 侧栏重新定位文件夹并迁移会话与项目级布局。

### 会话管理、搜索与命令面板

- 会话重命名、删除、归档 / 取消归档、Markdown 与 JSON 导出；导出内容为 AOT 安全实现。
- 会话分支（Fork）：任意用户 / 助手消息「从此处分叉」，或通过会话右键「创建分支会话」、命令面板 `session.fork` 复制整会话（空会话也可）；复制前缀历史、配置与独立 item ID，清空外部会话绑定 / 恢复状态 / 用量归零，源会话（含运行中）不受影响。
- 全局搜索（`Ctrl+K`）跨会话检索标题、消息正文、工具输出、Diff 与命令，标题命中优先排序。
- 命令面板（`Ctrl+Shift+P`）覆盖布局、面板、主题、刷新、新建 / 切换窗口、工作区与帮助等操作；空查询先显示「最近使用」（最多 6 条，持久化 `awadock.palette.recent.v1`），常用命令带真实快捷键徽章，搜索时最近匹配优先。
- `F1` 打开可搜索快捷键帮助中心：按全局、工作台与布局、终端与面板、文件与编辑器、会话及鼠标手势分组，支持多 token 过滤、清空与无匹配空态；`Esc` 仅关闭帮助，不误关其他对话框。
- 会话持久化键 `awadock.sessions.v1`；每场会话保留最近 60 条并裁剪超长文本。

### 本地斜杠命令与模型选择

- 内置 `/model`、`/mode`、`/thinking`：列出并切换 ACP `configOptions` 中的模型 / 会话模式 / 思考强度，按 value、名称或 1-based 序号精确匹配（精确 → 唯一前缀 → 唯一子串；歧义列候选、无匹配列可用项）；切换复用 `session/set_config_option` 并同步模型显示与 Toast/Notice。
- 内置 `/session [info|rename <标题>|archive|export]`、`/new`、`/stop`、`/retry`、`/reconnect`、`/help`：本地命令不追加用户气泡、不污染标题、不调用 Agent；`/model` 等运行中受限命令提示先 `/stop`；未知 `/xxx` 与普通文本仍透传 Agent。
- 键入 `/` 合并展示内置命令与 Agent 可用命令（本地优先、去重、内置/Agent 徽章）；`/model`、`/mode`、`/thinking`、`/session` 提供参数建议、当前标记与方向键 / Enter 选择，`Esc` 关闭建议并保护 IME composing。

### 会话中断恢复、重试与重连

- 持久化最近提示词、中断标记、恢复提示与连接状态：应用重启或崩溃后，原先 `Running` 的会话恢复为 `Idle` 并标记中断、追加一次本地说明（不重复追加），旧版会话 JSON 无损兼容；`LastPrompt` 不写入日志与 SupportBundle。
- 聊天面板新增恢复横幅与连接状态胶囊（未连接 / 重连中 / 已连接 / 连接中断）：提供「重试上轮」「重新连接」「忽略」动作，命令面板同步提供 `session.retry` / `session.reconnect`；斜杠命令 `/retry`、`/reconnect` 等价可用。
- `RetryLastTurnAsync` 复用上轮提示词且不重复追加用户气泡、不覆盖标题；`ReconnectSessionAsync` 调用可选 `IAcpConnectionControlHost` 检查并重建连接、恢复 `configOptions`，旧宿主降级为下一次发送自动恢复并明确提示。
- 错误按取消 / 连接断开 / 超时 / 鉴权 / 配额 / 缺失 CLI / 配置 / 未知分类，给出可重试与重连建议；诊断日志记录脱敏后的恢复事件，不记录提示词或密钥。

### 布局自由度、专注模式与面板弹出

- 左侧栏（默认 272px，220–420px）、右侧工具面板（默认 348px，280–560px）、底部终端（默认 236px，120–520px）边界可指针拖拽、方向键微调（Shift 加速）、双击 / Home 恢复默认、`Esc` / `pointercancel` 取消；尺寸持久化并接入「重置界面偏好」。
- 专注模式：标题栏按钮 / 命令面板 `view.focus` / 状态栏退出胶囊一键收起侧栏、右栏与底部，不修改底层开合状态，退出或 `Esc` 完整恢复。
- 紧凑密度：设置外观页或命令面板 `view.compact` 切换标准 / 紧凑，压缩标题栏、侧栏、消息、工具卡片与状态栏间距字号，持久化到 `awadock.ui.compact.v1`。
- 右侧全部 8 个工具（Changes / Git / Files / Agents / Extensions / Tools / Usage / Terminal）均可弹出为可停靠浮窗：`WindowKind` 新增 Files / Extensions / Tools 并兼容旧布局 JSON；支持右侧 dock 头拖出成浮窗，浮窗可自由拖动 / 分割停靠 / 吸附 / 最大化 / 最小化 / 关闭 / 撤销重做。
- 顶栏「整理」按钮强制单行不换行（`white-space: nowrap`、`min-width: max-content`）；左侧栏顶部新增明确收起按钮，右侧 dock 收起按钮带明确 title/aria。

### 对话流交互增强

- 默认折叠：工具调用（Diff / shell 命令 / 普通工具）与思考过程默认只显示摘要行，点击 header 展开/收起；折叠时不渲染正文 DOM；流式增长保持展开状态；长文本 1200 字符 / 16 行二级折叠保留在展开卡片内。
- 每会话子 Agent 侧边入口：ChatPane 右侧子 Agent tab（数量 + 运行中状态点）打开会话级抽屉，展示当前会话全部子 Agent 状态、提示词、输出、耗时与 Token；Esc / 关闭按钮 / 切换会话清理；主窗口、内部浮窗与独立会话窗口共享。
- 图片文件复制：文件预览的「复制图片」将原图解码为 Bitmap 写入系统剪贴板，「复制文件」将校验后的图片文件作为文件列表写入剪贴板；成功/失败本地化 Toast，无剪贴板环境安全降级，原图 bytes 计入预览缓存并可随立即释放缓存清理。

- 运行中队列：会话分析中仍可发送新消息，进入 FIFO 队列（输入框上方排队区可移除/清空）；当前回合结束自动推进下一轮，Stop / 删除 / 归档 / 退出清理。
- 跨会话 @：composer 的 `@` 按钮或输入 `@` 弹出其它会话候选（Running 优先，可按标题/项目过滤），选中为发送目标 chip 后消息路由到目标会话；目标运行中则排队，空闲则直接启动，支持取消与改选。
- 链接/地址复制与选中复制：消息正文可选中复制；Markdown 链接可点击打开；右键消息弹出上下文菜单，支持复制选中内容、复制/打开链接、复制代码块、复制整条消息与提取地址列表（URL / mailto / Windows / UNC / 绝对路径）。

### 无边框窗口、托盘快捷面板与角落停靠

- 自定义窗口外观：桌面端使用 `WindowDecorations.None` 单层自绘标题栏，系统原生标题栏不再叠加；支持标题栏拖拽、双击最大化/还原、最小化 / 最大化还原 / 关闭与四边四角缩放。设置 → 外观新增「窗口外观」三张样式卡片（云母玻璃 / 亚克力 / 经典纯色），跟随深浅主题并持久化到 `awadock.window.style.v1`；材质不支持时自动回退纯色，圆角与轻量玻璃层次保持可读。
- 窗口角落停靠与置顶：标题栏新增停靠 popover（2×2 角落卡片 / 取消停靠 / 置顶开关），支持左上 / 右上 / 左下 / 右下四角停靠、多显示器与负坐标选择、工作区/DPI 夹紧；`awadock.window.corner.v1` 与 `awadock.window.topmost.v1` 持久化并在启动恢复，接入「重置界面偏好」与命令面板命令（贴靠 / 取消停靠 / 置顶 / 窗口样式）。
- 常驻系统托盘：Windows 独立 STA 线程 + `Shell_NotifyIconW`，使用当前 exe 新图标；左键显示/恢复/激活主窗口，处理 `TaskbarCreated` 重新注册，退出时 `NIM_DELETE` 并清理线程与图标；Browser / Headless / 非 Windows 安全降级。
- 托盘右键卡片快捷面板：AwAUI 无边框 Acrylic 单例小窗（失焦 / `Esc` 自动收起），包含当前 logo / 版本 / 项目 / 状态、显示主窗口 / 新建会话 / 专注模式 / 主题切换、三张窗口样式卡片、2×2 角落停靠 / 取消停靠 / 置顶开关、最近会话与设置 / 退出；按鼠标与工作区做多显示器 / DPI 夹紧。
- 新应用图标：`assets/app.ico` 由当前 `assets/icon.png` 重新生成 16–256 多尺寸版本，用于 exe / 窗口 / 任务栏 / 托盘；应用内标题栏与「关于」页品牌 logo 同步为当前图标。
- 全部工具窗口独立化：Changes / Git / Files / Agents / Extensions / Tools / Usage / Terminal 均可从右侧 dock 头部、终端头部、内部浮窗头或启动参数 `--detach-tool <tool>` 拆出为独立 OS 窗口，支持自由拖拽、四边四角缩放、置顶前任务栏项、重新停靠与运行期清理；无多窗口能力的宿主自动降级为内部浮窗。

### 性能与内存优化

- 聊天窗口只渲染最近 60 条消息，顶部「显示更早的 N 条消息」分批加载并保持滚动锚点；切换 / 重开会话重置窗口，隐藏消息仍完整保留在 Store（不影响持久化 / 搜索 / 分叉 / 导出）。
- 工具输入 / 输出超过 1200 字符或 16 行默认折叠为前 800 字符 / 12 行预览，按 item 独立展开 / 收起，流式增长保持状态。
- 内存压榨：ACP 连接池最多 3 条、空闲 90 秒回收（20 秒后台扫描 / LRU 淘汰 / 活跃保护）；休眠会话内存历史裁剪到最近 60 条并同步 hidden 计数；编辑器撤销历史 60 步 / 2 MB；终端输出 1500 行；关闭标签 / 切工作区释放历史与预览缓存。
- 渲染缓存预算与生命周期释放：AwAUI 渲染缓存收紧为 GPU 总资源 32 MiB / GPU 图片 16 MiB / GPU 图层 8 MiB / 光栅图片 16 MiB / 字形 4 MiB；窗口失焦 3 秒后非激进释放、最小化 2 秒后激进释放、持续后台每 60 秒周期释放，恢复或激活时取消旧计划；Browser 与无头宿主安全降级。
- 诊断面板新增「内存与缓存」摘要（含保留解码图片缓存占用/预算）与「立即释放缓存」按钮：可手动收缩非运行会话消息（保留最近 160 条）、编辑历史 / 搜索匹配、图片 / 文档预览、终端多余行、工作区搜索 / 时间旅行缓存、空闲 ACP 连接与渲染缓存（`UIHost.TrimMemory(true)`），返回释放摘要并写脱敏日志；不删除磁盘会话 / 项目 / 草稿 / 凭据。
- 文件树大目录虚拟化：超过 80 行时仅挂载可视区 + 6 行 overscan（单次窗口上限 64 行），上下 spacer 保持滚动高度；滚动仅在窗口边界变化时重绘；筛选、展开/折叠、清空筛选与大文件夹展开自动重算并夹紧偏移，保留点击、拖拽移动、根目录放置区与行内操作，小树仍全量渲染。

### 诊断日志、系统通知与自动更新

- 诊断日志 500 条环形缓冲，记录 Toast、Agent 回合 / 权限等待、文件保存等事件；支持级别 / 来源 / 关键词过滤、Markdown / JSON 导出与清空。
- **诊断包导出**：一键生成脱敏后的 Markdown / JSON / ZIP 支持包（ZIP 含 `bundle.md`、`bundle.json`、`manifest.json` 与 SHA-256 清单），包含应用 / 系统 / 工作区摘要、会话 / 扩展 / 模型 / 能力统计、最近错误与警告、有界日志条目；附带额外凭据脱敏、PEM 私钥脱敏、高熵密钥识别、用户目录用户名掩码与长度裁剪；支持面板内预览、复制与保存到本机文档目录。
- 日志自动脱敏：覆盖 Bearer 令牌、`sk-` / `ghp_` / `github_pat_` 等常见密钥前缀及 `password` / `authorization` 等字段（含引号包裹值）。
- 桌面端在 Agent 完成 / 失败时发送系统通知（Windows PowerShell 隐藏窗口调用 `NotifyIcon`）；通知开关持久化到 `awadock.notify.enabled.v1`，非 Windows 或失败时安全降级并记录日志。
- 应用内自动更新（桌面端）：默认通过 GitHub `releases/latest` 网页重定向检测最新 tag（不再依赖未登录 GitHub REST API 的 60 次/小时限流），构造 `AwaDock.exe` / `SHA256SUMS.txt` 地址并校验下载；可选 `GITHUB_TOKEN` / `GH_TOKEN` 才走 API 增强发布说明。后台检查失败按指数退避自动重试（1 分钟起、上限 30 分钟），成功后每 4 小时周期复查；发现新版本时顶部显示持久更新横幅（「下载更新并自动重启 / 查看详情 / 稍后」，已下载则「重启并安装」），侧栏与设置页同步提示；`SHA-256` 校验、独立 PowerShell 助手备份/替换/重启（保留工作目录、失败回滚）、跳过版本、关闭自动检查、HTTPS 与 512 MB 上限均保留。

### 主题、国际化与无障碍

- 「浅色晴空 / 深色午夜」双主题：清透白面与低眩光石墨，系统蓝强调；统一 radius / spacing / motion Token、明暗对比度修正、窗口 acc-* 激活态、细滚动条、hover / active / focus-visible 反馈与 `prefers-reduced-motion` / `prefers-contrast` 降级。
- 设置中心搜索：跨外观 / 工作区 / 模型账户 / 更新 / 快捷键 / 关于全目录的多 token（AND、大小写不敏感）搜索，覆盖 zh-CN / en-US 标题、说明与关键词；设置弹窗提供结果列表、Tab 命中徽章、空态与清除，点击/Enter 跳转对应 Tab，Esc 优先清空搜索。
- 安全重置：设置「关于」页提供两步确认的「重置界面偏好」——重置主题/语言、面板与布局、侧栏筛选/置顶/折叠、命令面板最近使用与当前项目布局并持久化，同时保留会话、项目、文件标签/草稿、模型档案、账户/凭据、首次引导与自动更新偏好。
- 简体中文 / English 双语切换：AOT 安全词条表共 1779 条，中英全量对齐并通过占位符一致性测试；默认 zh-CN，设置页切换即时生效并持久化到 `awadock.lang.v1`。
- 外壳、设置、命令面板、会话对话框与主要业务面板均已接入本地化；部分 Core 生成文案仍以中文为主（见「已知限制」）。
- 可点击区域提供 `role="button"`、`tabindex`、`aria-label` / `title`；补齐 `:focus-visible` 与 `prefers-reduced-motion` 降级。

---

## 界面截图

| 深色 · 左右并排 + Agent Hub | 浅色 · 默认工作台 |
| --- | --- |
| ![深色 Agent Hub](docs/assets/screenshot-dark-agents.png) | ![浅色主界面](docs/assets/screenshot-light-main.png) |

| 四宫格 · 多会话 + Git 窗口 | 浮窗 · 右侧面板弹出为可拖拽窗口 |
| --- | --- |
| ![四宫格](docs/assets/screenshot-dark-quad.png) | ![浮窗](docs/assets/screenshot-dark-float.png) |

| 设置与关于 | 浏览器端 · WebAssembly 离线演示 |
| --- | --- |
| ![设置](docs/assets/screenshot-dark-settings.png) | ![浏览器浅色](docs/assets/screenshot-browser-light.png) |

> 截图取自早期版本（v1.0.1 / v1.1.0）的实机运行；演示会话内容、Token 与成本为 `DemoCatalog` 中的虚构演示数据（见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)）。真实 ACP 会话的数据全部来自本机 Agent CLI 进程。

---

## 快速开始

**环境要求**：.NET SDK **10.0**（当前发布使用 `10.0.402` 构建）；桌面端支持 Windows / macOS / Linux，发布脚本当前产出 Windows x64 的 NativeAOT 单文件。

```powershell
# 1. 克隆
git clone https://github.com/mrsealhh/awa-dock.git
cd awa-dock

# 2. 运行桌面端（Debug，默认带 F12 DevTools）
dotnet run --project src\AwaDock.Desktop\AwaDock.Desktop.csproj

# 3. 运行全部测试（1174 条核心 + 618 条无头 UI 集成 = 1792 条）
dotnet test AwaDock.slnx

# 4. 发布 NativeAOT 单文件（Windows x64，输出 artifacts\AwaDock.exe 与 SHA256SUMS.txt）
powershell -File scripts\release-desktop.ps1

# 5. 本地运行浏览器端（WebAssembly）
dotnet publish src\AwaDock.Browser\AwaDock.Browser.csproj -c Release -o artifacts\browser
python -m http.server 8080 --directory artifacts\browser\wwwroot
```

> 浏览器端请通过 HTTPS 或 `localhost` 访问；若静态服务器不支持 `.br` / `.gz` 预压缩文件，可让其直接返回未压缩副本。

桌面端与浏览器 URL 共用启动参数解析：

| 桌面端参数 | 浏览器查询参数 | 作用 |
| --- | --- | --- |
| `--dark` / `--light` | `?dark=1` / `?light=1` | 指定主题 |
| `--tool changes\|git\|files\|extensions\|tools\|agents\|usage` | `?tool=agents` | 打开右侧对应面板 |
| `--layout single\|cols2\|cols3\|quad\|rows2\|left-stack\|left-right-stack` | `?layout=quad` | 套用布局模板 |
| `--scene quad\|float\|terminal` | `?scene=quad` | 预设展示场景 |
| `--active demo-auth\|demo-worktree\|demo-review` | `?active=demo-review` | 切换焦点会话 |
| `--size 1560x960` | —（使用浏览器窗口尺寸） | 桌面窗口逻辑尺寸（默认 1400×840） |
| `--settings` / `--bottom` / `--no-right` / `--no-sidebar` | `?settings=1` / `?bottom=1` / `?panel=0` / `?sidebar=0` | 其它直达状态 |
| `--fresh` | `?fresh=1` | 忽略已保存偏好，以默认布局启动 |

---

## 使用指南

### 连接 Agent

1. 在终端确认本机 CLI 可用并已登录：`opencode --version`（OpenCode 原生支持 ACP：`opencode acp`）。
2. 启动 AwaDock，点击顶栏工作区卡片选择仓库目录（桌面端弹出原生文件夹选择框，也可在「设置与关于 → 工作区」切换）。
3. 新建会话，在左侧后端列表或输入框左下角后端芯片选择 **OpenCode / Claude Code / Codex**；桌面端默认使用 OpenCode，Demo 仅作为离线演示后端。
4. 输入任务并发送：AwaDock 启动本机 Agent 进程，按协议或 JSONL 通道实时回流并渲染结果。

| 后端 | 传输与命令 | 支持能力 |
| --- | --- | --- |
| **OpenCode** | **ACP**：`opencode acp`（JSON-RPC 2.0 over stdio） | 能力协商；`session/new` / `session/resume`；流式文本与思考；工具调用与 Diff；权限请求；Token 与费用；会话标题；子 Agent 会话；模型 / 思考 / 模式配置与斜杠命令 |
| **Claude Code** | 检测到 `claude-agent-acp` / `claude-code-acp` 走 **ACP**；否则回退 `claude -p --output-format stream-json --verbose --permission-mode bypassPermissions [--resume <id>] "<prompt>"` | ACP 同上；回退通道解析 `system(init)` / `assistant(content)` / `user(tool_result)` / `result(usage,total_cost_usd)` |
| **Codex** | 检测到 `codex-acp` 走 **ACP**；否则回退 `codex exec --json --skip-git-repo-check "<prompt>"` | ACP 同上；回退通道解析 `thread.started` / `item.*` / `turn.completed(usage)` / `turn.failed` |

> 模型与账号沿用各 CLI 自己的配置；AwaDock 不保存明文密钥，可选 API Key 仅安全保存在系统凭据管理器。若本机未安装所选 CLI，输入框仍可使用，但会降级到离线演示脚本并在对话中提示。桌面端无界面自检：`.\artifacts\AwaDock.exe --agent-check opencode`，结果写入 `%TEMP%\awadock-agent-check.log`。

### 工作区与文件编辑

- 在顶栏切换工作区；右侧「工作区文件」以目录树展示文件，可预览文本、Markdown、常见栅格图片与文档元数据。
- 点击文件进入多标签编辑器，草稿与撤销 / 重做历史按标签独立保存；`Ctrl+S` 保存当前标签，`Ctrl+Shift+S` 全部保存。
- `Ctrl+F` / `Ctrl+H` 打开内联查找 / 替换栏，支持大小写、全词、上 / 下一个与替换全部；`Ctrl+Z` / `Ctrl+Y` / `Ctrl+Shift+Z` 撤销重做。
- 拖动文件 / 文件夹行到目标目录行或根目录放置区即可移动，也可在行操作点「移动到…」用内联目录选择器；`Esc` 可取消拖拽，移动后自动同步打开标签、草稿与展开状态。
- 保存前校验磁盘内容版本，外部改动会触发冲突横幅；可重新加载、覆盖保存或继续编辑。
- 新建 / 重命名 / 删除为直接文件操作，不进入回收站，请谨慎处理。

### 侧栏与会话组织

- 侧栏顶部可输入关键词筛选会话（标题、项目、后端、状态）；按 `Esc` 或点清除按钮恢复全部会话，无匹配时有明确空态与清除入口。
- 会话右键菜单可「置顶会话 / 取消置顶」，置顶会话排在所属项目分组最前并显示星标。
- 点击项目头左侧 chevron 可折叠 / 展开项目会话列表，折叠时保留会话数量 badge；筛选命中时自动展开，清空筛选后恢复原折叠状态。

### 斜杠命令与会话恢复

- 在输入框键入 `/` 查看内置与 Agent 命令：`/model` 选择模型、`/mode` 选择模式、`/thinking` 选择思考强度、`/session` 查看或重命名 / 归档 / 导出会话；`/stop` 中断当前回合，`/retry` 重试上轮请求，`/reconnect` 重新连接当前 ACP 会话，`/help` 查看全部命令。
- `/model` 等支持参数建议和方向键 / Enter 选择；切换通过 ACP `session/set_config_option` 生效并同步显示当前模型。
- 上轮取消、超时、连接中断或应用重启导致未完成时，聊天区会显示恢复横幅：点「重试上轮」重新发送上轮请求、「重新连接」重建 ACP 连接并恢复会话、「忽略」仅收起提示；连接状态胶囊显示未连接 / 重连中 / 已连接 / 连接中断。
- 若主动重连成功且外部会话仍存在，会在聊天中提示并恢复会话配置；旧宿主不支持主动检查时提示下一次发送自动恢复。应用重启后的中断会话会保留历史并标记「已中断」，不会卡在运行中。
- 在任意用户 / 助手消息点「从此处分叉」或会话右键「创建分支会话」/ 命令面板 `session.fork` 可复制当前历史创建分支，用于尝试不同方案而不改动原会话。
- 设置弹窗顶部搜索栏可跨 Tab 搜索主题、语言、更新、模型账户、重置等设置项，点击结果/Enter 直接跳转，Esc 清空搜索；「关于」页的「重置界面偏好」经二次确认后恢复默认界面但保留会话、项目、文件草稿、模型档案与账户凭据。
- 后台更新检查默认通过 GitHub Releases 网页跳转识别最新版本（无需登录 API），失败自动退避重试、成功后每 4 小时复查；发现新版本时顶部出现更新横幅，可一键「下载更新并自动重启」或稍后处理。
- 拖动侧栏、右侧工具面板、底部终端边界可自由调整尺寸，双击恢复默认；点标题栏按钮或命令面板 `view.focus` 进入专注模式，`Esc` 还原；在设置外观页或命令面板 `view.compact` 切换标准 / 紧凑密度。
- 右侧工具面板顶栏的弹出按钮可把任意工具（含 Files / Extensions / Tools）弹出为可停靠浮窗；拖动右侧 dock 标题也能拖出。设置 `view.compact` 与布局尺寸可通过「重置界面偏好」恢复默认。
- 长会话顶部「显示更早的 N 条消息」分批加载历史，长工具输出可展开 / 收起；诊断面板「内存与缓存」可查看托管内存与缓存摘要并点击「立即释放缓存」收缩会话消息、历史、预览、终端与空闲 ACP 连接。

### Time Travel

- 在右侧「Time Travel」面板查看每轮快照、选择快照查看文件级差异。
- 恢复前确认范围（代码 / 对话 / 全部），系统会自动备份受影响文件。
- 会话运行中不可恢复；需要先停止当前回合。

### 扩展、MCP 与能力库

- 在右侧「扩展中心」维护 MCP 服务器、Skills 与 Plugins；配置写入工作区 `opencode.json`，保留未知字段。
- 使用「探测」验证 MCP 是否可连、返回多少工具；探测会临时启动本地进程或请求远程 URL，结果不持久化，配置变更后自动失效。
- 在「能力库」页签从内置离线目录或自定义 HTTPS 目录安装能力包；包内容与写入路径均经过校验，可卸载并清理安装清单。

### Tool Hub

- 在右侧「工具索引」聚合当前已探测的 MCP 工具、Skills、Plugins 与内置能力。
- 按名称、来源、标签或描述搜索，固定需要的工具并将数量控制在预算内。
- 复制 / 导出 Markdown 或 JSON 能力清单与 `tool_search` 规格，作为 Agent 提示或按需加载清单使用。

### 模型与账户

- 在「设置与关于 → 模型与账户」维护供应商预设、账户引用与角色默认模型。
- 账户可记录 CLI 登录类型、OAuth 说明或环境变量名；API Key 通过系统凭据保险库安全保存，偏好与诊断导出只保留引用状态、不含明文。
- 将角色配置应用到当前会话时，AwaDock 通过 ACP `session/set_config_option` 下发；不支持该能力的会话仅更新显示并提示。

### 快捷键

| 快捷键 / 手势 | 作用 |
| --- | --- |
| `Enter` / `Shift + Enter` | 发送消息 / 输入框内换行 |
| `Ctrl + K` | 全局搜索（标题 / 消息 / 工具输出 / Diff / 命令） |
| `Ctrl + P` | 工作区快速打开与全文搜索 |
| `Ctrl + Shift + P` | 命令面板 |
| `F1` | 打开可搜索快捷键帮助中心 |
| `/`（输入框开头） | 打开内置 + Agent 斜杠命令与参数建议 |
| `Ctrl + Tab` / `Ctrl + Shift + Tab` | 循环切换可见舞台窗口 |
| `Alt + 1..9` | 激活第 N 个可见舞台窗口 |
| `Ctrl + \`` | 展开并聚焦底部终端 |
| `Ctrl + S` / `Ctrl + Shift + S` | 保存当前编辑标签 / 全部保存（编辑器内） |
| `Ctrl + F` / `Ctrl + H` | 查找 / 替换（编辑器内） |
| `Ctrl + Z` / `Ctrl + Y` / `Ctrl + Shift + Z` | 撤销 / 重做（非输入区为布局历史，编辑器内为文本历史） |
| `Esc` | 取消拖拽 / 清空筛选 / 关闭查找栏、命令面板、帮助或菜单 |
| 拖动标题栏或侧栏会话行 | 移动浮窗 / 把会话拖入舞台五向停靠位 |
| 拖到边缘 / 四角 | 左 / 右半屏、顶部最大化、四角四宫格吸附 |
| 拖动分界线 / 双击分界线 | 调整左右 / 上下分屏比例 / 重置为 0.5 |
| 点击标签 × | 关闭窗口视图，会话保留在侧栏 |

---

## 架构与技术栈

AwaDock 使用 **纯 C# + AwAUI 0.3.8** 从零实现，不套 WebView，不使用 XAML。桌面端通过 NativeAOT 发布为单文件，浏览器端通过 WebAssembly 离线运行，两端共享同一套 UI 核心与业务逻辑。

```
┌──────────────────────────── AwaDock.Core（纯 C#，无 UI / 无第三方依赖）────────────────────────────┐
│ DockEngine / DockState / DockJson     MarkdownLite     DiffUtil     GitCatalog / GitCommands / GitPatch │
│ AgentEventParser（OpenCode / Claude / Codex）   ToolPresenter   DemoCatalog   Localization（1779 条） │
│ SessionExport / SessionSearch   TimeTravel   WorkspaceFiles / Operations   ModelProfiles              │
│ ExtensionsCatalog / McpProtocol / CapabilityLibrary   ToolHub   DiagnosticsLog   UpdateLogic          │
└───────────────────────────────────────────────────────────────────────────────────────────────────────┘
                    ▲ 被 UI 与宿主共同引用
┌──────────────────────────── AwaDock（共享 UI 核心，.awaui + CSS，AOT 安全）──────────────────────────┐
│ AppStore（State<T> 响应式仓库：Dock / Sessions / Git / Terminal / Time Travel / 文件 / 模型与账户 /   │
│           扩展 / 诊断 / 偏好）   IHostServices                                                        │
│ MainView.awaui（顶栏 · 侧栏 · 标签 · 舞台 · 浮窗 · 吸附预览 · 分屏线 · 右栏 · 终端 · 设置 · 命令面板）│
│ ChatPane · TimeTravelPanel · MarkdownView · DiffView · GitPanel · ChangesPanel · AgentsPanel          │
│ FilesPanel · ExtensionsPanel · ToolHubPanel · ProfilesPanel · DiagnosticsPanel · TerminalPanel        │
└───────────────────────────────────────────────────────────────────────────────────────────────────────┘
        ▲                                                    ▲
┌───────┴──────────────────────┐              ┌───────────────┴─────────────────────────┐
│ AwaDock.Desktop（NativeAOT）  │              │ AwaDock.Browser（WebAssembly）           │
│ DesktopHostServices：         │              │ DemoHostServices：离线演示、无本机进程    │
│ · 本机 CLI 进程 / ACP 客户端   │              │ 与桌面端共用全部页面 / 状态 / 样式         │
│ · 文件 / Git / Time Travel    │              │                                         │
│ · 扩展 / MCP 探测 / 能力库     │              │                                         │
└──────────────────────────────┘              └─────────────────────────────────────────┘
```

### 项目结构

```
awa-dock/
├─ src/
│  ├─ AwaDock.Core/       布局引擎 / Agent 解析 / ACP 协议 / Markdown / Diff / Git / 会话 / Time Travel /
│  │                      工作区文件 / 模型档案 / 扩展与 MCP / 能力库 / Tool Hub / 诊断 / 本地化 / 更新逻辑
│  ├─ AwaDock/            共享 UI：Pages / Components(.awaui) / Stores / Services / Styles
│  ├─ AwaDock.Desktop/    桌面宿主：NativeAOT、本机 CLI / ACP 客户端、文件与 Git、通知与更新 partial
│  └─ AwaDock.Browser/    WebAssembly 宿主：Program + wwwroot（index.html / main.js / 字体 / 图标）
├─ tests/
│  ├─ AwaDock.CoreTests/  1174 条核心测试：布局 / 解析 / Markdown / Diff / Git / 文件 / Time Travel /
│  │                      模型档案 / 扩展 / MCP / 能力库 / Tool Hub / 诊断 / 本地化 / 安全回归
│  └─ AwaDock.Tests/      618 条 AwAUI.Headless 集成测试（真实挂载 MainView，模拟点击与输入）
├─ scripts/               release-desktop.ps1（NativeAOT）· deploy-browser.ps1
├─ tools/                 make_icon.py · screenshot-desktop.ps1 · ui-drag-test.ps1
├─ docs/assets/           界面截图与图标
├─ assets/                app.ico / icon.png
└─ LICENSE · THIRD-PARTY-NOTICES.md · CHANGELOG.md
```

### AwAUI 的使用方式

- **纯 C# `.awaui` 单文件组件**：`AwAUIMarkupBuiltInNamespaces=none`，由 `AwAUI.Markup` 在构建期通过 Roslyn 源生成；不使用 XAML 或 WebView 套壳。
- **设计令牌**：`AwAUI.Shadcn` / `AwAUI.Tailwind` 注册主题，`Styles/app.css` 定义全量组件样式与设计令牌，不依赖外部 CSS 运行时。
- **细粒度响应式**：`State<T>` / `State<T>.Update` 承载布局、会话条目流、用量、Git、终端输出与偏好；`Reactive.Effect` 驱动自动滚动；`Ref<Element>` + `GetBoundingClientRect` 完成指针坐标到归一化布局的换算。
- **原生交互**：`@onpointerdown/@onpointermove/@onpointerup/@onpointercancel`、指针捕获、`KeyEvent`、`InputEvent`；平台差异仅在宿主层通过 `Platform.Preferences`、`Platform.Files.PickFolderAsync`、`Platform.Launcher.LaunchUriAsync` 等注入。
- **无头测试**：`UIRoot.Mount(MainView)` + `Input.DispatchClick` 覆盖 618 个真实交互场景；`AwAUI.DevTools` 仅在 Debug 引用，AOT Release 自动裁剪。

---

## 安全与隐私

- **本地优先**：桌面端只在本机运行用户已安装并登录的 Agent CLI；模型与账号沿用各 CLI 配置，AwaDock 不保存 OAuth 令牌或明文密钥；可选 API Key 仅写入系统凭据管理器并以引用元数据关联，偏好文件、Toast、日志与 SupportBundle 均不含明文。
- **离线演示**：浏览器端是纯前端 WebAssembly 离线演示，不启动本地进程、不连接本机 CLI；演示数据为 `DemoCatalog` 中虚构内容。
- **更新校验**：自动更新仅接受 HTTPS 下载，校验 GitHub 资产 digest（旧版回退 `SHA256SUMS.txt`），安装前二次校验本地文件 SHA-256，执行 512 MB 大小上限，替换前备份并在失败时回滚。
- **能力包校验**：能力库仅接受 HTTPS 目录与下载地址（重定向 ≤3、8 秒超时），下载内容强制 SHA-256 校验；写入路径限制在 `.opencode/skills` 与 `.opencode/commands` 等安全范围，拒绝路径穿越、绝对路径与重解析点。
- **路径与输入边界**：工作区文件读写、Time Travel 快照恢复、Git 分支名与 worktree 路径均做边界与注入校验；ACP `fs/read_text_file` 拒绝重解析点 / ADS / 设备名并限制 4 MB。
- **外链限制**：桌面端打开外部链接仅允许 `http` / `https`，避免自定义协议触发本地程序。
- **诊断脱敏**：诊断日志与导出自动遮蔽 Bearer 令牌、常见密钥前缀与密码字段。
- **审计加固**：v1.6.0 起对 ACP、Time Travel、更新、Git、模型配置、诊断脱敏等模块进行独立审核并补充回归测试（详细报告仅本地留存，不随仓库分发）。

---

## 测试与质量

```powershell
dotnet test AwaDock.slnx --nologo
```

- **AwaDock.CoreTests**：1174 条通过，覆盖布局 / 吸附 / 浮窗 / JSON 持久化；OpenCode / Claude / Codex 事件解析与 `ToolPresenter`；`DiffUtil` / `MarkdownLite` / `GitCatalog` / `DemoCatalog`；Git 分支 / Worktree / 提交图 / hunk 补丁 / 提交详情；会话导出与搜索 / 分支切片与标题；聊天窗口切片与工具折叠常量；文件读写 / 目录树 / 缓存 / 移动校验 / 操作校验 / 图片检测；编辑器查找替换与 60 步 / 2 MB 有界历史；侧栏筛选 / 快捷键目录 / 设置目录搜索；本地斜杠命令解析与配置匹配；Agent 失败分类与恢复建议；ACP 连接键/LRU/过期策略（3 条 / 90 秒）；更新 Feed 解析 / tag URL 构造 / 版本比较；窗口枚举旧布局兼容；Time Travel；模型与账户档案 / 凭据引用；扩展配置 / 技能解析 / MCP 协议 / SSE / 资源读取 / Prompt 获取；能力库；Tool Hub / 本地 MCP 网关可执行代理；诊断日志 / 脱敏 / 导出；渲染缓存预算 / 生命周期释放策略；文件树窗口计算与边界；窗口角落停靠几何与多屏/DPI 夹紧；托盘面板定位与后台消息解码；本地化一致性与面板键；安全回归。
- **AwaDock.Tests**：618 条通过，真实挂载 `MainView` 的 AwAUI.Headless 交互测试，覆盖工作台布局、侧栏会话拖拽停靠与菜单分屏、侧栏筛选 / 置顶 / 折叠、ACP 配置、权限审批、持久化、Git 操作、会话管理 / 搜索 / 命令面板最近使用与快捷键帮助、会话分支（消息按钮 / 会话菜单 / `session.fork`）、本地斜杠命令 `/model`/`/mode`/`/thinking`/`/session`/`/retry`/`/reconnect` 与参数建议、会话中断恢复横幅 / 重试 / 重连 / 旧宿主降级、聊天消息窗口化 / 滚动锚点 / 工具输入输出折叠、文件编辑 / 目录树缓存 / 文件扫描 / 文件夹操作 / 拖拽移动 / 移动到选择器 / 多标签 / 查找替换 / 撤销重做 / 冲突处理 / 草稿跨重启恢复 / 全部保存、设置搜索 / 重置界面偏好、布局缩放 / 专注模式 / 紧凑密度 / 全工具弹出 / 右侧 dock 拖出 / 侧栏折叠、内存与缓存诊断清理 / 休眠会话裁剪 / 渲染缓存释放、文件树大目录虚拟化与滚动窗口、更新横幅 / 自动重试 / 周期轮询 / 跳过版本、Time Travel、模型与账户安全凭据、扩展与 MCP 探测 / 资源读取 / Prompt 获取、能力库、工具索引、诊断日志与通知、中英文切换与面板本地化、自定义窗口 chrome / 样式卡片 / 角落停靠与置顶、托盘右键卡片面板 / 最近会话 / Dispatcher 接线、无边框缩放命中、独立会话 / 全部工具独立 OS 窗口 / detach / reattach / 关闭清理、工具与思考默认折叠、会话侧子 Agent 抽屉、图片/文件剪贴板复制、运行中队列 / 跨会话 @ / 链接地址提取与右键复制 / 选中复制、安全回归。
- 浏览器端与桌面端共用 UI 与状态，核心逻辑不依赖宿主平台，便于 AOT / WASM 双端验证。

---

## 已知限制与路线图

### 已知限制

- 文件预览支持文本 / Markdown、常见栅格图片，以及 DOCX / XLSX / PPTX 文本、PDF 元数据与文本层、音频 / 视频容器信息；完整排版与音视频解码播放仍需外部应用。
- Codex 的 `file_change`、Claude 的 `Edit` 等没有内联 Diff 文本时，AwaDock 会从 `old_string/new_string` 或补丁文本合成展示用 Diff；特殊工具的字段映射可能需按 CLI 版本微调。
- Claude Code / Codex 可用性取决于本机 CLI 登录与配额；端到端实机验证以 OpenCode 为主。
- 桌面端 ACP 连接缓存仅在当前进程生命周期内有效（最多 3 条，空闲 90 秒回收，活跃连接受保护）；应用重启后的外部会话恢复依赖 Agent 的 `session/resume` / `session/load`，若外部会话不存在则会按新会话处理；如需长期保持更多并发 Agent 连接，可在后续版本提供可配置策略。
- 文件树虚拟化使用固定估算行高（46px + 1px 行距）与上下 spacer，滚动条总高度可能与真实 CSS 布局存在少量像素偏差，不影响窗口行正确性与交互。
- 独立会话窗口与独立工具窗口当前在运行期维护，重启应用后不会自动重建；关闭独立工具窗口后可从右侧 dock / rail / 终端重新打开或再次独立打开。
- 无边框窗口、托盘与右键卡片面板当前以 Windows 桌面为主；非 Windows 平台不显示托盘，窗口材质/圆角不可用时自动回退；Browser 与 Headless 不创建真实托盘或弹窗。
- 产品首页与浏览器在线演示分路径发布：根路径 `https://mrsealhh.github.io/awa-dock/` 为推广首页，`https://mrsealhh.github.io/awa-dock/app/` 为 WebAssembly 离线演示；旧收藏夹中的根路径会进入首页，需点击「在线体验」进入 `/app/`。
- 模型账户中心不保存 OAuth 令牌或明文密钥；API Key 仅通过系统凭据保险库保存（桌面端为 Windows 凭据管理器，浏览器 Demo 仅会话内存），非 Windows 或旧宿主明确提示不支持；OAuth / CLI 登录仍沿用本机 CLI 自身凭据；将模型配置应用到真实 ACP 会话依赖会话返回匹配的 `configOptions`，`/model` / `/mode` / `/thinking` 同样只对暴露配置项的 ACP 会话生效，旧 JSONL 回退通道不支持会话内切换。
- 扩展中心只编辑工作区 `opencode.json` 并展示 Skills；AwaDock 不常驻托管 MCP 进程，真实挂载由 CLI 在下次会话 / 重启时读取；MCP 探测支持 tools / resources / prompts 列表与服务器说明，并支持 **读取资源内容（`resources/read`）** 与 **获取提示（`prompts/get`，支持声明参数）**；资源订阅与 OAuth 鉴权尚不支持；远程 MCP 目前支持静态 headers 与环境变量展开，不支持自动重定向。
- 编辑器脏草稿按「工作区 + 相对路径」跨重启持久化（最多 12 条 / 单条 512 KB / 总计 1 MB），支持「全部保存」与 `Ctrl+Shift+S`；文件 / 目录重命名与删除（删除目录带确认）为直接操作，无回收站 / 撤销；保存与重命名 / 删除 / 关闭互斥。
- 能力库仅接受 HTTPS 目录与下载地址并强制 SHA-256 校验；不执行任何脚本，只安装 MCP / Skill / Plugin 声明；不提供官方在线仓库，需用户自行配置可信目录 URL。
- Tool Hub 基于当前已探测的 MCP 工具与扩展快照，工作区切换后需手动刷新；可一键写入固定工具清单、`tool_search` 与 `tool_invoke` 规格及 Skill，并提供本地 MCP stdio 工具网关 `AwaDock.exe tool-gateway --workspace <path>`：`tool_search` 按需检索，`tool_invoke` 将实际工具调用转发到工作区 `opencode.json` 中配置的已启用上游 MCP 服务器（stdio / Streamable HTTP），内置请求超时、并发上限与输出截断；网关配置需合并进 `opencode.json` 并重启会话后生效。
- 诊断包支持 Markdown / JSON / ZIP 与直接保存到本机文档目录；脱敏覆盖常见凭据、PEM 私钥、用户目录用户名与保守阈值的高熵密钥，无法保证识别所有自定义编码密钥。
- 本地化已覆盖外壳、设置、主要面板与主要 Toast，但部分 Core 生成的校验错误 / Git 结果摘要 / 诊断导出文本以及 v1.8 新增的能力库、工具索引与工作区接入区块仍以中文为主。
- 桌面系统通知仅实现 Windows 气泡通知；命令面板为「执行并收集输出」模式，不提供全交互 PTY（如 vim / top）；浏览器端为离线演示，不连接本地 CLI；当前为单主窗口内的应用内浮窗，不提供操作系统级原生多窗口。
- 多标签编辑器已支持全部保存 / `Ctrl+Shift+S`、跨重启草稿恢复、逐标签撤销重做、查找替换与目录树 / 文件夹新建、重命名、递归删除、拖拽移动文件 / 文件夹与「移动到…」选择器，暂不支持批量多选移动、远程工作区（SSH / WSL）。
- 更新检查默认不依赖 GitHub API，但需要能访问 `github.com`；旧版本（≤ v2.6.0）自身仍内置旧 API 检查逻辑，需手动升级到包含新逻辑的版本后自动通知与免限流检查才会生效；网络不可用时自动指数退避重试，不会阻塞应用使用。

### 路线图

- 为本地 MCP 工具网关提供官方可信目录索引与更细粒度的上游权限 / 审计策略。
- 编辑器增强：批量多选文件操作 / 复制粘贴、完整音视频解码播放、内置浏览器、SSH / WSL 远程工作区。
- 完成剩余 Core 生成文案与新增面板 / 诊断包 / 工作区接入的英文化；操作系统原生独立多窗口、移动端访问、更多 Agent 后端适配器。
- OAuth 账户流程与跨平台凭据保险库（非 Windows）、MCP 资源订阅与 OAuth 鉴权探测、更多 CLI 版本工具映射。

---

## 开发说明

- AwaDock 是独立实现的开源项目，并非现有项目的换皮、Fork 或套壳。
- 项目开发过程使用 AI 编程助手辅助完成需求拆解、代码编写、测试与文档整理，并经过人工指令驱动与结果验收；本机 OpenCode CLI 亦作为解析器的真实对照数据源。
- 界面图标为手写 SVG 路径；桌面端默认干净启动并读取真实项目目录，不再注入演示会话、演示后端或演示工作区；离线演示数据仅在浏览器预览与无头测试宿主按需启用，不含任何真实账号或密钥。

## 第三方依赖与许可

| 组件 | 版本 | 用途 | 许可 |
| --- | --- | --- | --- |
| **AwAUI**（`AwAUI`、`AwAUI.Markup`、`AwAUI.Shadcn`、`AwAUI.Tailwind`、`AwAUI.Icons.Lucide`、`AwAUI.Desktop.App`、`AwAUI.Browser.App`、`AwAUI.Headless`、`AwAUI.DevTools`） | 0.3.8 | 纯 C# UI 引擎、Markup 编译器、设计令牌、无头测试、DevTools | MIT |
| **Noto Sans SC Medium**（GB2312 常用字子集） | — | 桌面端内嵌 + 浏览器端字体 | SIL OFL 1.1 |
| **xUnit / Microsoft.NET.Test.Sdk** | 2.9.3 / 18.13.0 | 测试（仅开发期） | Apache-2.0 / MIT |

- 交互概念致敬 **[OMP Studio](https://github.com/the-snowpear/omp-studio)**（MIT，the-snowpear）；AwaDock 的界面、布局引擎、事件解析器与演示数据均为独立实现，详见 [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)。
- 外部 CLI（OpenCode / Claude Code / Codex）仅由用户在桌面端本机调用，AwaDock 不包含或重新分发其二进制与凭据，相关商标归各自权利人所有。

## 许可证

[MIT](LICENSE) © 2026 mrsealhh
