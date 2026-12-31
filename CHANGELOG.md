# Changelog

## v3.0.4 — 2026-12-30

### 运行中消息队列
- `ChatSession` 新增 `QueuedMessages`（`QueuedMessage(Id, Text)`）与队列锁；`AppStore.Send` 在会话 `Running` 时不再丢弃消息，而是入队并 Toast 提示；当前回合结束清理 CTS/权限、记录结果并保存后自动按 FIFO 取队首启动下一轮（仅在未释放、未取消、会话仍存在且未归档时推进）；用户气泡在真正开始该轮时追加。
- 新增 `EnqueueMessage` / `RemoveQueuedMessage` / `ClearQueuedMessages`；`Stop`、删除会话、归档与 `Dispose` 同步清空队列；新增 `StartUserTurn` 统一回合启动逻辑。
- ChatPane 输入框上方新增 `.chat-queue` 排队区（计数、消息预览、移除 / 清空）；运行中同时显示 Stop 与 Send，发送自动排队；占位符与提示补充「发送将加入队列」。

### 跨会话 @ 沟通
- 新增 `SessionMentionCandidates`（排除当前/归档会话，按标题、项目/workspace、backend、id 过滤，Running 优先）与 `SendToSession`：目标运行中则加入其队列，空闲则启动目标回合；当前会话不追加/不切换；目标缺失或归档安全失败并 Toast。
- Composer 新增 `@` 按钮与 `@query` 候选浮层（`.mention-suggest` / `.mention-row`）：显示状态点、标题、项目、backend、状态与排队数，支持上下选择、Enter、Esc，与 `/` 斜杠互斥；选择后移除 `@query` 并显示目标 chip（`.composer-mention-chip`），可取消或改选，发送路由到目标会话并给出「已发送 / 已加入队列」本地化 Toast。
- 独立会话窗口与主窗口共享 Store，跨会话消息与队列状态实时可见。

### 链接 / 地址右键复制与选中复制
- 新增 Core `ChatLinkExtractor`：提取 http/https URL、mailto、Windows 盘符路径、UNC 路径与可识别的绝对 `/path`，自动去重、清理尾部标点并避免 `/stop` 等误报；提供 Web 链接安全校验。
- `MarkdownLite` `MdSpan` 保留 `[label](url)` 的链接并识别裸 http(s)/mailto；`MarkdownBlockView` 渲染 `.md-link` / `role=link`，支持可选 `OpenLink` 回调（仅 http/https）。
- ChatPane 消息/思考/工具/子 Agent/错误/提示支持右键 `.chat-context-menu`：复制选中内容、复制/打开链接、复制代码块、复制整条消息、提取地址列表（截断显示、点击复制、http 可打开）；右键 Markdown 链接优先显示该地址；Esc/点击外部关闭并限制在聊天区内。
- 消息正文、Markdown、代码块、思考/工具/错误/队列文本启用 `user-select: text`；新增可选 `ITextClipboardHost` 与桌面实现，复制统一经 `AppStore.CopyTextAsync` 并 Toast「已复制 / 失败」；无剪贴板环境安全失败。

### 校验
- 合计 **1174 core + 618 headless UI = 1792 条全部通过**；Localization 词条 **1779** 条中英对齐；NativeAOT 构建约 27.03 MB；版本号升级至 v3.0.4。

## v3.0.3 — 2026-12-30

### 对话流默认折叠：工具调用 / 命令执行 / 思考过程
- 新增 `ChatViewWindow` 默认折叠规则（`DefaultToolBodyExpanded=false`、`DefaultThinkingExpanded=false`、`IsToolBodyVisible`、`IsThinkingVisible`）：所有工具卡片（Diff、shell 命令执行、普通工具、todo/other）默认只显示 header 摘要（状态、标题、+/- 行数、耗时、展开指示），点击 header 展开/收起正文；折叠时不渲染 Diff/命令/输入输出 DOM，降低长会话内存与渲染压力。
- 思考过程默认折叠为标题行（思考过程 + 字数/摘要），点击展开/收起全文；流式增长保持用户当前展开状态；切换/重开会话或条目移除时清理状态；原有 1200 字符 / 16 行长文本预览与展开逻辑保留在展开后的工具卡片内。
- 工具 header 与思考 header 补齐 `role=button`、`tabindex`、`aria-expanded` 与 `focus-visible` 样式，兼容深浅主题与紧凑密度。

### 每会话侧边子 Agent 查看入口
- `ChatPane` 右侧新增 slim 子 Agent tab（bot 图标 + 当前会话子 Agent 数量 badge，运行中状态点），主窗口 tile、内部浮窗、独立会话 OS 窗口自动共享。
- 点击打开会话级侧边抽屉（约 320px 宽，窄窗口/紧凑密度自适应，可滚动，关闭 X / `Esc` 关闭）：按出现顺序展示当前会话 `ItemKind.Subagent` 的状态、标题、提示词、输出、meta、tokens、duration，流式状态实时更新；无子 Agent 时显示空态「暂无子 Agent」。
- 抽屉状态为组件本地，切换会话/卸载自动关闭清理；全局右侧 AgentsPanel 保持原样。

### 图片文件复制
- 新增可选宿主接口 `IWorkspaceClipboardHost` 与桌面实现 `DesktopHostServices.Clipboard.cs`：
  - 「复制图片」：用 `ImageDecoder` 解码原图 bytes 为 AwAUI Bitmap，写入系统剪贴板 `SetImageAsync`，用后释放 Bitmap；
  - 「复制文件」：校验工作区路径与重解析点后通过 `Files.TryGetFileFromPathAsync` + `SetFilesAsync` 将图片文件写入剪贴板文件列表。
- `FilesPanel` 图片预览新增「复制图片 / 复制文件」按钮，中英文 Toast 成功/失败提示；Headless / Browser / 无剪贴板环境安全降级；`PreviewImageBytes` 计入预览内存估算，并接入 `TrimMemoryCaches` 清理。

### 校验
- 合计 **1154 core + 605 headless UI = 1759 条全部通过**；Localization 词条 **1747** 条中英对齐；NativeAOT 构建约 26.92 MB；版本号升级至 v3.0.3。

## v3.0.2 — 2026-12-30

### 新增：全部工具窗口支持独立 OS 窗口
- 将独立窗口能力从会话扩展到右侧全部 8 个工具（Changes / Git / Files / Agents / Extensions / Tools / Usage / Terminal）：每个工具可脱离主窗口成为独立顶层 OS 窗口（单例、独立任务栏项、可拖到桌面任意位置、四边四角缩放、最小化/最大化/关闭、重新停靠），共享同一 `AppStore`、主题与窗口样式；普通工具默认 760×760、终端 860×540。
- 新增 `DetachedToolWindow`、`AppStore.ToolWindows` 与 `ISessionWindowHost` 工具能力；detach 时关闭对应右侧 dock/底部终端/内部浮动窗口避免重复展示，重新停靠恢复主位置并触发必要加载；右侧 rail 点击已独立工具激活已有窗口；删除/重置/退出清理全部独立窗口；Browser / Headless / 无多窗口能力宿主自动降级为内部浮窗。
- 新增入口：右侧 dock 头部独立窗口按钮、底部终端头部「独立窗口」按钮、主窗口 tile / 内部 floating tool 窗口头独立按钮、启动参数 `--detach-tool <tool>`；AppIcon 新增 `detach-window` 图标，中英文文案补齐。

### 校验
- 合计 **1153 core + 598 headless UI = 1751 条全部通过**；Localization 词条 **1719** 条中英对齐；NativeAOT 约 26.85 MB；真实 smoke 验证 `--detach-tool files` 与 `--detach-tool terminal` 均创建独立 top-level 窗口并支持移动/缩放/关闭；版本号升级至 v3.0.2。

## v3.0.1 — 2026-12-30

### 修复：无边框窗口缩放
- 窗口外圈通过 AwAUI `NonClientHitTest` 暴露系统级边缘命中区（7px 四边/四角返回标准 resize kinds，最大化返回 Client），`App.ConfigureMainWindow` 显式设置 `Resizable=true`、`MinWidth=900`、`MinHeight=560`；主窗口与独立会话窗口共用 `WindowResizeHitTest` 纯逻辑，DOM 兜底排除内部 Resizer / Splitter / 浮窗缩放手柄。

### 新增：会话独立 OS 窗口
- 新增 `ISessionWindowHost` / `AwAuiSessionWindowHost` / `NullSessionWindowHost` 与 `DetachedSessionWindow.awaui`：每个会话可脱离主窗口成为独立顶层窗口（独立 HWND、ShowInTaskbar、无边框自绘标题栏、可拖拽到桌面任意位置、四边四角缩放、最小化/最大化/关闭、重新停靠），共享同一 `AppStore` 与 `ChatPane` 全部对话能力。
- 入口：侧栏会话菜单「在独立窗口打开」、主窗口 chat tile 头部与内部浮窗头部按钮、启动参数 `--detach-session <sessionId|new>`；侧栏点击 detached 会话优先激活已有独立窗口；关闭独立窗口保留会话，支持重新停靠回主窗；删除/归档/重置/退出自动关闭对应独立窗口；Browser/Headless/无多窗口能力宿主自动降级为内部浮窗。
- 新增 `SessionWindowTests` 等回归，覆盖 resize 命中、detach / reattach / close / delete / archive / reset / 降级 / 失败回滚、独立窗口组件渲染与入口 / Dock 清理。

### 校验
- 合计 **1153 core + 579 headless UI = 1732 条全部通过**；Localization 词条 **1715** 条中英对齐；NativeAOT 约 26.82 MB；实测主窗口与独立窗口四边/四角 `WM_NCHITTEST` 返回 10–17、真实拖拽缩放与独立窗口移动/关闭通过；版本号升级至 v3.0.1。

## v3.0.0 — 2026-12-30

### 自定义无边框窗口与窗口样式
- 桌面端改用 `WindowDecorations.None` 单层自绘窗口 chrome，移除系统原生标题栏；自绘标题栏支持拖拽、双击最大化/还原、最小化 / 最大化还原 / 关闭按钮与按坐标命中的四边/四角缩放（最大化时禁用缩放）。
- 设置 → 外观新增「窗口外观」三张样式卡片：云母玻璃（Windows 11 原生 Mica）、亚克力（Acrylic）、经典纯色；不可用自动回退纯色；深浅主题同步 `Window.SetTheme`，圆角 10px/边框/半透明玻璃层次；偏好持久化到 `awadock.window.style.v1`。
- 应用内标题栏与「关于」页品牌图标替换为当前 `assets/icon.png` logo，并嵌入 `icon-256.png` 作为窗口/托盘图标资源。

### 窗口角落停靠与置顶
- 新增 Core `WindowDockMath`：四角停靠（左上/右上/左下/右下）、工作区/多显示器选择、负坐标/DPI/极小工作区夹紧与取消停靠。
- 标题栏新增停靠 popover（2×2 角落卡片 + 置顶开关 + 取消停靠）；新增 `WindowShellController` / `IWindowShellHost` / `AwAuiWindowShellHost`，启动恢复；偏好 `awadock.window.corner.v1` / `awadock.window.topmost.v1`，接入「重置界面偏好」。
- 命令面板新增窗口贴靠/取消停靠/切换置顶/窗口样式命令与中英文文案。

### 常驻托盘与右键卡片快捷面板
- 新增 Windows 常驻托盘 `DesktopTrayService`：独立 STA 线程 + 隐藏顶层消息窗口 + `Shell_NotifyIconW`（v4），从当前 exe 图标提取 `assets/app.ico`，左键显示/恢复并激活主窗口，处理 Explorer `TaskbarCreated` 重注册与失败重试，退出时 `NIM_DELETE`/销毁图标/退出线程。
- 右键打开自绘卡片快捷面板（AwAUI 无边框 Acrylic 小窗，单例、失焦/Esc 关闭）：头部当前 logo/版本/项目/状态、快捷操作（显示主窗口/新建会话/专注模式/切换主题）、窗口样式三卡片、2×2 角落停靠 + 取消停靠 + 置顶开关、最近会话、设置/退出。
- 新增 `TrayPanelMath` 处理物理像素→逻辑 DIP、多显示器/负坐标/小工作区夹紧；托盘事件经 UI Dispatcher 派发；Browser/Headless/非 Windows 安全降级。
- 新增 `TrayIntegrationController` / `ITrayHost` / `ITrayPanelHost` / `AppStore.Tray`，`.tray-panel-root` 精致卡片样式与中英文文案。

### 图标与校验
- `assets/app.ico` 由当前 `assets/icon.png` 重新生成多尺寸版本（16/20/24/32/40/48/64/128/256），`tools/make_icon.py` 同步更新。
- 合计 **1153 core + 551 headless UI = 1704 条全部通过**；新增 `WindowDockMathTests`、`WindowShellTests`、`TrayPanelMathTests`、`TrayPanelTests`、`DesktopTrayTests` 等回归；Localization 词条 **1709** 条中英对齐；版本号升级至 v3.0.0。

## v2.9.0 — 2026-12-30

### 渲染缓存预算与生命周期释放
- 桌面端通过 `RenderCacheBudget` 接入 AwAUI `UseRenderCacheOptions` 硬预算：GPU 总资源 32 MiB、GPU 图片缓存 16 MiB、GPU 图层缓存 8 MiB、光栅图片缓存 16 MiB、字形缓存 4 MiB，限制集成显卡环境下的渲染资源驻留上限。
- 新增 `RenderMemoryTrimPolicy` / `RenderMemoryTrimCoordinator` / `UiHostRenderMemoryTrimHost`：窗口失焦 3 秒后执行非激进释放，最小化 2 秒后执行激进释放，持续后台空闲每 60 秒执行一次非激进释放；重新激活或恢复时取消旧计划，定时器回调统一投递到 UI 线程执行 `UIHost.TrimMemory(bool)`；Browser 与无头宿主安全降级。
- 诊断面板「内存与缓存」新增保留解码图片缓存占用/预算展示；「立即释放缓存」同步触发 `UIHost.TrimMemory(true)`，`MemoryTrimSummary` 与脱敏日志记录渲染缓存释放计数；不删除磁盘上的会话、项目、草稿或凭据。

### 文件树大目录虚拟化
- 新增 Core `FileTreeWindow` 纯逻辑：文件树超过 80 行时仅挂载可视区与 6 行 overscan（单次窗口上限 64 行），以顶部/底部 spacer 保持滚动高度；不超过 80 行继续全量渲染，保持小树 DOM、无障碍与现有测试稳定。
- `FilesPanel` 通过 `ScrollController.Scrolled` 监听滚动，仅在窗口边界变化时触发重绘，避免每像素滚动重建整棵 VDOM；展开/折叠、筛选、清空筛选、空结果与大文件夹展开都会重新计算窗口并安全夹紧偏移。
- 保留全部既有文件树交互：点击打开/展开、拖拽移动、根目录放置区、行内新建/重命名/删除/移动、选中态与 `.files-tree` 选择器。

### 校验
- 合计 **1127 core + 531 headless UI = 1658 条全部通过**；新增 `RenderMemoryTrimPolicyTests`、`RenderCacheBudgetTests`、`FileTreeWindowTests`、`FileTreeVirtualizationTests` 等回归；Localization 词条保持 1652 条中英对齐；版本号升级至 v2.9.0。

## v2.8.0 — 2026-12-30

### 内存与缓存压榨（针对多开常驻内存）
- ACP 连接池默认从 8 条 / 空闲 15 分钟收紧为 **3 条 / 90 秒**，新增 20 秒后台扫描、LRU 容量淘汰与活跃连接保护；`TrimAcpConnections` 可立即回收空闲连接，释放时清理 Timer/连接字典/事件订阅。
- 新增 `AppStore.Memory`：`TrimDormantSessionMemory(60)` 在保存、切会话、关窗口、切工作区等安全时机裁剪休眠会话内存历史并同步 `HiddenItemsCount`，不丢持久化数据；`TrimSessionMemory(160)` 可手动裁剪空闲非运行会话；`TrimMemoryCaches()` 清理会话消息、编辑器历史/搜索匹配、图片/文档预览、终端多余行、工作区搜索/时间旅行缓存与空闲 ACP 连接，返回释放摘要并记录脱敏诊断日志；幂等、不影响运行中会话/持久化会话/草稿/项目/凭据。
- 编辑器撤销历史预算从 100 步 / 8 MB 降到 **60 步 / 2 MB**，关闭/切换标签、外部重载、放弃编辑、切换工作区及时释放；交互式终端输出缓冲 **3000 → 1500 行**。
- 诊断面板新增「内存与缓存」卡片（托管内存、会话、消息、标签、预览占用摘要）与「立即释放缓存」按钮，补齐中英文文案与测试。

### 聊天渲染窗口化与长工具折叠
- 新增 Core `ChatViewWindow`：聊天面板默认只渲染最近 60 条消息，顶部「显示更早的 N 条消息」按 60 条分批加载并保持滚动锚点；切换/重开会话重置窗口；流式追加保持最新窗口；隐藏消息仍完整保存在 Store 中，不影响持久化/搜索/分叉/导出。
- 工具输入/输出超过 1200 字符或 16 行默认折叠为前 800 字符/12 行预览并显示「展开全部（共 N 字符）/ 收起」，按 item/字段独立维护，流式增长保持状态，避免长输出撑爆 DOM。
- 追加 `content-visibility` 离屏渲染提示与精简样式。

### 布局自由度：面板缩放、专注模式与紧凑密度
- 左侧栏（默认 272px，220–420px）、右侧工具面板（默认 348px，280–560px）、底部终端（默认 236px，120–520px）支持拖拽 `.sidebar-resizer` / `.right-resizer` / `.bottom-resizer`、键盘方向键微调、Shift 加速、Home/双击恢复默认、Esc/pointercancel 取消；尺寸通过 `awadock.layout.*` 持久化并接入「重置界面偏好」。
- 新增专注模式 `FocusMode`：标题栏 `.focus-toggle`、状态栏退出胶囊、命令面板 `view.focus` 一键隐藏侧栏/右栏/底部；不改写底层开合状态，Esc（无弹窗且无输入聚焦）退出并完整恢复。
- 新增紧凑密度 `CompactMode`（`awadock.ui.compact.v1`）：设置外观页标准/紧凑选项、命令面板 `view.compact`、设置搜索项、`.dock-root.is-compact` 压缩标题栏/侧栏/消息/面板/状态栏间距字号。

### 右侧工具自由弹出与顶栏修复
- `WindowKind` 追加 `Files` / `Extensions` / `Tools`（保持旧枚举与 JSON 兼容）；`PopOutTool` 覆盖全部 8 个右侧工具，WindowBody 渲染对应面板；右侧 dock 头所有工具显示 `.dock-popout` 按钮，支持拖出 dock 头成为浮窗，可自由拖动/停靠/吸附/最大化/最小化/关闭/撤销重做/持久化。
- 修复顶栏「整理」按钮被压缩成竖排：`.layout-btn` / `.layout-btn-arrange` 强制 `white-space: nowrap`、`min-width: max-content`，窄屏横向滚动且文字不换行。
- 左侧栏顶部新增明显收起按钮 `.side-collapse-btn`，侧栏折叠后 `.sidebar-toggle` 高亮并带 `aria-expanded`；右 dock 收起按钮增加 `.dock-collapse` 标记与本地化 title。

### 文件树与预览性能
- 新增 `AppStore.FileCache`：按文件列表引用+筛选词缓存 `WorkspaceFileTree`、按树+展开集合缓存可见行，重复读取返回同一实例；刷新/文件变更/移动/展开/筛选/切换工作区自动失效；暴露 `FileTreeBuildCount`/`FileVisibleRowsBuildCount` 供测试。
- 桌面宿主 `ListWorkspaceFilesCore` 改用 `DirectoryInfo.EnumerateFileSystemInfos` 单次枚举 + 相对路径前缀迭代栈，避免逐文件 `GetAttributes`/`FileInfo`/`GetRelativePath`；扩展忽略 `.venv`、`__pycache__`、`vendor`、`Pods`、`coverage` 等常见依赖/缓存目录；`ReadWorkspaceFileCore` 单次打开有界读取 512KB。
- 点击文件立即创建选中 loading 标签并展示加载态；`LocatedLines`/`MetaLine` 增加扫描缓存；移动选择器复用树缓存，大文本预览与拖拽交互不再反复拆分/重建。

### 产品推广首页与站点结构
- 新增 `site/` 产品首页（`index.html`/`site.css`/`site.js`/`site/assets`）：仿 Awaf 风格的深色渐变/网格/玻璃卡片设计，含粘性 Nav、Hero、指标条、8 项核心能力、4 步工作流、v2.8 更新、截图画廊、架构对比、下载双卡、FAQ、Footer、SEO/OG/JSON-LD、移动端菜单与 reduced-motion 支持；无外部 CDN 依赖。
- `scripts/deploy-browser.ps1` 改为 gh-pages 根发布推广首页、`/app/` 发布 WebAssembly 体验；`AppStore.SiteUrl` 指向首页、`PagesUrl` 指向 `/app/`；浏览器入口相对路径验证通过；README 同步首页与 `/app/` 链接。

### 验证
- 合计 **1110 core + 526 headless UI = 1636 条全部通过**；Localization 词条 1652 条中英对齐；版本号升至 v2.8.0。

## v2.7.0 — 2026-12-30

### 更新检查免限流与自动通知
- 新增 Core `UpdateFeed`：默认通过 `github.com/.../releases/latest` 网页跳转解析最新 tag 并安全构造 `AwaDock.exe` / `SHA256SUMS.txt` 下载地址，不再依赖未登录 GitHub REST API（60 次/小时/IP 限流）；可选 `GITHUB_TOKEN` / `GH_TOKEN` 才尝试 API 增强标题/说明/发布时间，失败自动降级；兼容 Atom 发布流解析。
- `UpdateCheckResult` 新增 `TransientFailure`；后台检查改为循环：启动延迟检查，失败按指数退避重试（60 秒起、上限 30 分钟），成功后每 4 小时周期复查；关闭开关取消循环、重开重新调度、Dispose 清理；瞬时失败保留已发现的 `UpdateAvailable`，自动检查不反复弹 Toast。
- 顶部新增持久 `.update-banner`：后台发现新版本即展示「下载更新并自动重启 / 查看详情 / 稍后」，已下载后变为「重启并安装」；`awadock.update.banner.v1` 记录已关闭的版本 tag，新版本自动重新展示；`skip` 版本隐藏横幅；更新设置页自动检查说明。

### 会话分支（Fork）
- 新增 Core `SessionFork`（前缀切片 `SliceForFork` / `CopyAllForFork`、非终态 Tool/Subagent 归一化 `Done`、`ForkTitle` / `UniqueForkTitle`）与 Store `AppStore.SessionFork`：`ForkSessionAtItem(sourceId, itemId)` 从任意消息分叉，`ForkSessionFromEnd(sourceId)` 复制整会话（空会话也可）。
- 分支继承后端/模型/工作区/分支/配置选项/回合计数与独立新 item Id 的历史副本；清空 `ExternalSessionId`、`Cts`、`LastPrompt`、恢复提示/中断标记、归档、待处理权限、Agent 命令，`Status=Idle`、`Usage` 归零；源会话（含运行中）完全不受影响，新会话追加、打开并持久化。
- ChatPane 用户/助手消息新增「从此处分叉」按钮；SessionRow 菜单新增「创建分支会话」；命令面板新增 `session.fork` 与中英文文案。

### 文件树移动（拖拽 + 移到…选择器）
- `IWorkspaceFolderOpsHost` 新增带默认实现的 `MoveWorkspaceFolderAsync`；Desktop 安全实现复用路径校验与串行 IO 锁，拒绝越界、忽略目录、保留名/ADS、自身/后代循环、目标冲突、重解析点/符号链接逃逸；Demo 内存实现同步移动目录与后代内容。Core 新增 `WorkspaceOperations.ValidateMoveFolderPath` / `FolderMoveDestination`。
- Store 新增 `MoveWorkspaceFolderAsync(relativePath, targetFolder)`：成功后才一次性同步文件列表、标签路径、草稿、预览、展开/选中目录与创建目录集合，失败不产生半状态；补齐 `MoveWorkspaceFileAsync` 同目录拒绝。
- Files 面板支持文件/文件夹行指针拖拽至目录行或根目录放置区（6px 阈值、拖拽标签、目标高亮、`Esc`/`pointercancel`/失焦取消、拖拽后抑制误点击），行操作新增「移动到…」内联选择器（合法目录列表、筛选、确认、键盘 Esc/Enter），点击预览/展开不回归。

### 设置中心搜索与安全重置
- 新增 Core `SettingsCatalog`：覆盖外观（主题/语言/布局/整理）、工作区（目录/引导/后端/ACP）、模型与账户、更新、快捷键、关于与重置，支持 zh-CN/en-US 文案、Tab 名与关键词；多 token AND、大小写不敏感、稳定排序与按 Tab 计数。
- 设置弹窗新增 `.settings-search` 搜索栏、Tab 命中徽章、结果列表、无匹配空态、清除按钮；点击结果/Enter 跳转对应 Tab，Esc 优先清空搜索且不关闭设置弹窗，输入不触发全局快捷键。
- `AppStore.ResetInterfacePreferences()` 重置主题浅色、zh-CN、侧栏/右栏/底部面板、隐藏归档、侧栏筛选/置顶/折叠、命令面板最近使用、当前项目默认布局并持久化；保留会话、项目、工作区、文件标签/草稿、模型档案、账户/凭据、引导与自动更新偏好；About 页新增两步确认「重置界面偏好」、Toast 与脱敏诊断日志。

### 验证
- 合计 **1053 core + 474 headless UI = 1527 条全部通过**；Localization 词条 1610 条中英对齐；版本号升至 v2.7.0。

## v2.6.0 — 2026-12-29

### 本地斜杠命令中心与 /model 模型选择
- 新增 Core `SlashCommands` / `SlashConfigOptions` 与 Store 本地命令执行：`/model`、`/mode`、`/thinking` 按 value / name / 1-based 序号匹配 ACP `configOptions`（精确 → 唯一前缀 → 唯一子串；歧义列候选、无匹配列可用项），调用既有 `SetAcpConfigOptionCoreAsync` 切换并同步模型显示与 Toast/Notice。
- 新增 `/session [info|rename <标题>|archive|export]`、`/new`、`/stop`、`/retry`、`/reconnect`、`/help`：本地命令不追加用户气泡、不污染标题、不调用 `RunAgentAsync`；运行中按命令策略允许或提示先 `/stop`；未知 `/xxx` 仍透传 Agent。
- ChatPane 合并内置命令与 Agent 可用命令（去重、本地优先、内置/Agent 徽章）；`/model`、`/mode`、`/thinking`、`/session` 提供参数建议和当前标记，支持方向键 / Enter 选择、Esc 关闭与 IME composing 保护；无 Agent 命令时斜杠按钮仍可用。
- 补齐中英文文案与 `/* v2.6 slash commands ... */` 样式区块，覆盖解析、配置匹配、各本地命令、UI 建议与键盘交互测试。

### 会话中断恢复、重试与重连
- 新增 Core `AgentRecovery`：分类取消、连接断开、超时、鉴权、配额、缺失 CLI、配置与未知错误，给出可重试 / 建议重连与本地化提示，不把普通回答文本误判为异常。
- 会话持久化新增最近提示词 `LastPrompt`（上限 16k，不进入日志/SupportBundle）、`Interrupted`、`RecoveryNotice` 与连接状态；旧 JSON 无损兼容；应用重启/崩溃后原 `Running` 会话恢复为 `Idle`、标记中断并追加一次本地说明，避免静默丢失。
- 新增 `RetryLastTurnAsync`（复用上轮提示词重试，不重复追加用户气泡、不覆盖标题）、`ReconnectSessionAsync`（调用可选 `IAcpConnectionControlHost`，支持成功/失败/配置更新/旧宿主 fallback）与 `DismissRecoveryNotice`；命令面板新增 `session.retry` / `session.reconnect`，并接入 `/retry`、`/reconnect`。
- ChatPane 新增恢复横幅与连接状态胶囊（未连接 / 重连中 / 已连接 / 连接中断），提供「重试上轮」「重新连接」「忽略」按钮与防重复点击；SessionRow 显示中断状态；诊断日志记录恢复事件并脱敏，不写入提示词或密钥。

### 桌面端 ACP 持久连接与重连运行时
- 新增 `AcpConnectionPolicy` / `AcpConnectionManager` 与 `DesktopHostServices` 的 `IAcpConnectionControlHost` 实现：按 `backendId + 规范化 workspace + externalSessionId` 复用存活 ACP 连接，每会话串行锁，缓存上限 8 条、空闲 15 分钟过期、LRU 淘汰且保护活跃连接。
- 首轮 `session/new` 后保留连接供后续轮次复用，不再每轮重启进程；配置切换优先复用已有连接；取消时发送 `session/cancel` 并在 5 秒宽限期等待正常结束以保留连接，超时才强制终止并移出缓存；连接异常/进程退出时自动剔除，下一轮通过 `session/resume` 恢复。
- 显式重连在存在外部会话 id 时强制 `session/resume` / `session/load` 成功后才缓存连接，失败不伪装成功且截断脱敏 stderr；`IsAcpSessionConnectedAsync` 只读检查，`DisconnectAcpSessionAsync` 幂等断开；`ExitForRestart` / `--agent-check` / 进程退出注册 best-effort 清理。

### 验证
- 合计 **973 core + 430 headless UI = 1403 条全部通过**；Localization 词条 1517 条中英对齐；版本号升至 v2.6.0。

## v2.5.0 — 2026-12-29

### 编辑器 productivity：查找替换、逐标签撤销重做与内联查找栏
- 新增 Core `EditorSearch`（字面量查找、大小写 / 全词匹配、Unicode 标识符边界、匹配行列与起止偏移、循环上/下一个、替换当前/全部并保留原始 CRLF/LF/CR 行尾、5000 匹配上限与超长文本保护）和 `TextEditHistory`（100 步 / 8 MB 有界历史、去重与分支截断）。
- 每个打开标签独立维护 undo/redo 历史，切换标签保留、保存后保留、外部重载/关闭/删除/工作区切换正确重置；新增 `UndoEditDraft` / `RedoEditDraft` 与查找替换状态动作，草稿变化自动重算并 clamp 匹配索引，替换全部超限整体失败不产生半截草稿。
- 编辑器工具条新增撤销 / 重做 / 查找 / 替换按钮与禁用态；编辑区新增内联查找替换栏（匹配计数、上/下一个、大小写 `Aa`、全词 `W`、替换当前 / 全部替换、内联错误与空态）；支持 `Ctrl+F`、`Ctrl+H`、`Ctrl+Z`、`Ctrl+Y`、`Ctrl+Shift+Z`、`Enter` / `Shift+Enter`、`Esc` 与既有 `Ctrl+S` / `Ctrl+Shift+S`；同步当前匹配选区并补齐中英文文案。

### 键盘优先工作流：命令面板最近使用、快捷键帮助中心与舞台窗口切换
- 命令面板记录成功执行的命令（去重、最近优先、最多 6 条，持久化 `awadock.palette.recent.v1`）：空查询先显示「最近使用」分组，再显示排除重复的「全部命令」；搜索时最近匹配优先；常用命令显示真实快捷键徽章，底部补充 `↑↓ / Enter / Esc` 提示。
- 新增 Core `ShortcutCatalog`（全局、工作台与布局、终端与面板、文件与编辑器、会话、鼠标手势分组）与可搜索快捷键帮助中心：支持多 token 过滤、清空、无匹配空态、分组展示与本地化；全局 `F1` 打开/关闭，`Esc` 仅关闭帮助不误关其它对话框，IME 输入与已打开面板不抢键。
- 新增 `AppStore.StageWindows`：`Ctrl+Tab` / `Ctrl+Shift+Tab` 循环切换可见舞台窗口，`Alt+1..9` 激活第 N 个窗口；顺序先按布局树叶子排列再按 Id 排浮窗，排除最小化窗口，切换不写入布局撤销历史；命令面板新增 `window.next` / `window.prev` / `terminal.focus` / `editor.save` / `editor.saveAll` 等命令。

### 侧栏会话组织：快速筛选、会话置顶与项目分组折叠
- 侧栏新增会话筛选输入与计数：按空白拆分多 token 全部命中（不区分大小写），匹配标题、项目名/路径、后端显示名、中英文状态文案与归档状态，不扫描消息正文；支持清除按钮、无匹配空态与 `Esc` 清空，归档区域同样过滤且筛选不改真实会话/活动会话/工作区。
- 新增会话置顶：右键菜单「置顶会话 / 取消置顶」、行内星标徽章与 `is-pinned` 状态；持久化 `awadock.sidebar.pins.v1`（AOT 安全 JSON 数组、容错读取、加载清理悬空 Id、删除会话清理），组内置顶排最前并保持其余相对顺序，归档/取消归档保留置顶。
- 新增项目分组折叠：项目头 chevron 切换（阻止冒泡不触发项目切换）、`aria-expanded`、折叠时隐藏会话并显示数量 badge；持久化 `awadock.sidebar.collapsed.v1` 并按规范化项目路径匹配；筛选激活时命中分组自动展开但不改写持久折叠状态。

### 验证
- 合计 **938 core + 385 headless UI = 1323 条全部通过**；Localization 词条 1392 条中英对齐；版本号升至 v2.5.0。

## v2.4.0 — 2026-12-29

### 侧栏会话拖拽停靠与菜单分屏
- 侧栏会话行支持超过阈值的拖拽：显示随指针移动的会话标签（标题 / 项目 / 状态点）与原行 `.is-dragging` 状态；进入舞台后实时显示与移动窗口一致的 5 向停靠引导及舞台边缘吸附，仅在目标 / 区域变化时更新。
- 松手按落点打开或移动会话：未打开会话自动创建并落位，已最小化 / 浮出的会话恢复并停靠，已在舞台的窗口可直接移动分割树节点；防重复叶，整次拖拽仅记录一步布局历史并支持 `Ctrl+Z` 撤销；`Esc` / `pointercancel` / 失焦安全取消且不产生脏状态。
- 会话右键菜单新增在右侧 / 左侧 / 上方 / 下方分屏打开与作为浮窗打开，以及打开 / 聚焦入口；无其它窗口时退回整舞台 / 浮窗默认规则。新增 Core `DockEngine.OpenOrMoveAtZone` / `OpenOrMoveAtSnap` / `OpenOrFloat`。

### 工作区文件目录树与文件夹级操作
- Files 面板升级为可折叠目录树：目录优先排序、展开 / 折叠、子项数量、层级缩进、全部展开 / 全部折叠；路径筛选自动展开命中父目录，清空后恢复原展开状态；保留原有文件选择、预览、编辑器与测试选择器兼容。
- 新增目录级操作：在选中目录内新建文件 / 文件夹、重命名目录、递归删除目录（带确认）；操作后同步更新打开标签路径、选中项、预览、草稿与展开状态，删除目录内打开文件自动关闭并提示；目录与路径安全校验覆盖穿越、隔离目录、Windows 保留名 / 非法字符 / ADS、移动到自身子目录与符号链接 / 重解析点拒绝。
- 新增可选宿主接口 `IWorkspaceFolderOpsHost`：桌面宿主通过串行 IO 锁与后台 Task 实现安全创建 / 移动 / 递归删除（处理只读项并拒绝链接逃逸）；Demo 宿主提供内存实现，未实现接口的旧宿主回退明确提示。新增 Core `WorkspaceFileTree` 与 `WorkspaceOperations` 文件夹校验。

### 模型账户 API Key 安全凭据库
- 新增可选宿主接口 `ISecretVaultHost`：桌面端以纯 P/Invoke 接入 Windows 凭据管理器（`AwaDock:account:<id>`，UTF-16，读取 / 写入后清零临时缓冲），Demo 端使用会话内存保险库；不新增 NuGet 依赖。
- 账户认证方式新增「API Key（安全保存）」：偏好文件只保存引用键名与状态元数据，绝不写入密钥明文；支持保存、留空保留、清除已保存密钥、校验凭据存在性、删除账户时同步清理及宿主不支持 / 失败时明确报错；API Key 明文不进入偏好、Toast、诊断日志或 SupportBundle。
- Profiles 面板新增密码输入框、已保存 / 已清除 / 未保存徽章、清除密钥按钮与账户列表安全状态；补齐中英文文案与回归测试。

### 验证
- 合计 **912 core + 359 headless UI = 1271 条全部通过**；Localization 词条 1254 条中英对齐；版本号升至 v2.4.0。

## v2.3.0 — 2026-12-29

### 停靠交互精修与布局撤销/重做
- 新增 Core `DockHistory`（20 步有界撤销/重做栈）与 Store 布局事务：停靠/分割、模板切换、整理、浮出/吸附、最大化、最小化/恢复、打开/关闭窗口、重置布局、分隔线比例结束均记录为单步；拖动中间帧不污染历史。
- 支持 `Ctrl+Z` / `Ctrl+Shift+Z` / `Ctrl+Y`（输入框/文本域聚焦时不拦截）、顶栏撤销/重做/重置按钮与命令面板命令及禁用态。
- 拖拽体验精修：浮窗/已停靠窗口统一起始阈值；指针离开舞台隐藏引导；按 `Esc` 取消拖动并回滚且不入历史；自身拖拽与非法目标保护；舞台边缘吸附与窗口内部五向引导视觉区分；分隔线拖动高亮、光标切换与双击恢复 0.5 比例；引导增加无障碍状态语义。

### 交互式持久终端与工作区快速打开/全文搜索
- 新增可选宿主接口 `IInteractiveTerminalHost`：桌面端启动长期 PowerShell 会话，逐行 stdin/stdout/stderr 实时回流、当前目录与就绪同步、Ctrl+C 中断、进程退出自动重启/撤离、释放与切换工作区时终止进程树；Demo 宿主提供离线模拟会话，旧宿主自动回退到兼容的一次性执行。
- Terminal 面板新增交互输入行、历史上下键、Ctrl+C/Ctrl+L、连接状态/目录提示、停止/清屏与自动滚底；`Ctrl+\`` 快速聚焦终端；输出行上限 3000 行并清理 ANSI 控制字符。
- 新增 Core `WorkspaceSearch` 与 `Ctrl+P` Files 模式：路径模糊匹配（最近/已打开优先）、工作区文本内容异步搜索（忽略二进制/忽略目录/大小与结果上限、可取消、loading/错误/空态），Enter 打开文件或跳转到命中行并高亮定位。

### 首次启动引导、项目级布局与缺失项目修复
- 新增三步首次启动引导（选择/添加项目文件夹、检测本机 OpenCode / Claude Code / Codex CLI、开始第一场会话），支持 `--skip-onboarding` / `--fresh`、稍后跳过、设置页重新打开；Demo 宿主不误弹真实 CLI 引导。
- Dock 布局改为项目级持久化（`awadock.dock.v2` 按规范化项目路径隔离，旧 `awadock.dock.v1` 自动迁移），按项目保存活动会话（`awadock.projects.active-sessions.v1`）；切换项目先保存再加载目标布局，不串项目。
- `ProjectRegistry.Relocate` / `AppStore.RelocateProjectAsync`：缺失项目可在 ProjectHub/侧栏重新定位目录并迁移会话、布局与活动会话；取消/无效目录/打开空路径给出明确 Toast 且不丢当前项目。

### 验证
- 合计 **862 core + 337 headless UI = 1199 条全部通过**，版本号升至 v2.3.0。

## v2.2.0 — 2026-12-29

### 任意分割树停靠与丝滑拖放引导
- Core 新增 `DockNode` 不可变分割树（横向 / 纵向任意递归分割、每层比例、`TidyTree`），`DockState.Root` 参与持久化，旧 `StageLayout` / `Slots` 数据自动迁移且兼容既有模板。
- 拖动任意停靠或浮动窗口时实时命中目标窗口，显示 上 / 下 / 左 / 右 / 中 五方向停靠提示（半透明目标框、落点高亮、方向图标与标签）；松手直接按提示分割、替换或舞台边缘停靠，无需二次操作。
- 支持任意分割树分隔线拖动调整比例、兄弟提升、窗口不丢失、重复叶防护；保留原有边缘吸附与模板按钮。新增 17 Core + 4 真实布局管线 UI 测试。

### 多项目整合工作台
- 新增 Core `ProjectRegistry`：项目路径规范化去重、固定 / 最近排序、重命名、颜色与分支记录、缺失目录保留、AOT 安全 JSON 编解码及损坏容错。
- 新增 `AppStore.Projects`：持久化 `awadock.projects.v1`，启动自动登记当前 / 会话工作区；支持打开项目（切换 Workspace 并刷新 Git / 文件 / 扩展 / 能力库）、从文件夹添加、移除（不删文件与会话）、固定、重命名、按项目新建会话与恢复上次会话。
- 标题栏项目切换器 + 最近项目快捷入口 + 新 `ProjectHub` 弹窗（固定 / 最近分组、当前标识、缺失提示、内联重命名、打开文件夹、空状态）；侧栏按注册项目分组展示会话，显示项目路径 / 分支 / 状态与新建会话入口。

### 对标 OMP Studio 的视觉与交互打磨
- 建立统一 radius / spacing / type / motion Token 与明暗对比度修正；优化 titlebar、项目与会话列表密度、窗口激活态与 `acc-*` 色调、聊天气泡 / 工具卡片 / Diff、右侧面板分段控件、滚动条、弹层与设置导航。
- 统一 hover / active / focus-visible 反馈与克制动效，提供 `prefers-reduced-motion` 与 `prefers-contrast` 降级；差距清单见 `Desktop\AICoding\awa-dock\omp-style-gap.md`。

### 验证
- 合计 **783 core + 305 headless UI = 1088 条全部通过**，版本号升至 v2.2.0。

## v2.1.0 — 2026-12-28

### 编辑器草稿持久化与全部保存
- 新增 `AppStore.EditorDrafts.cs`：脏草稿按「工作区 + 相对路径」持久化到 `awadock.editor.drafts.v1`（AOT 安全 JsonSerializerContext），记录文本、基线 hash 与更新时间；400ms 防抖，退出 / 标签切换 / 保存 / 取消 / 重命名 / 删除 / 切换工作区时清理或落盘。
- 草稿上限 12 条、单条 512 KB、总计 1 MB；启动与切换工作区时恢复当前工作区脏草稿为打开标签并保持未保存状态，磁盘文件已删除时保留草稿并提示覆盖重建。
- 新增「全部保存」按钮与 `Ctrl+Shift+S`，`SaveAllFilesAsync()` 顺序保存全部脏标签，失败/冲突不阻断其他标签并汇总提示；补充中英文文案。

### MCP 资源读取与 Prompt 获取
- `McpProtocol` 新增 `resources/read` 与 `prompts/get` 请求构建与结果解析：文本资源、安全 base64 blob 解码（128 KB 预览上限）、二进制 / 截断 / 大小元数据；Prompt 描述、角色消息、非文本占位与参数元数据解析及长度上限。
- 桌面端 stdio 与 Streamable HTTP/SSE 探测宿主实现资源读取与 Prompt 获取，统一超时、取消、HTTP/协议错误处理；演示宿主提供确定性示例数据。
- 新增 `AppStore.Mcp.cs` 状态与并发/过期结果保护；ExtensionsPanel 的 Resources / Prompts 页签支持「读取内容」与「获取提示」（含声明参数输入、加载 / 错误 / 截断 / 关闭状态预览）。

### 本地 MCP 网关可执行代理
- `AwaDock.exe tool-gateway --workspace <path>` 在 `tool_search` 之外新增 `tool_invoke` 元工具：支持 `server/tool`、`mcp:server/tool`、清单 id 与唯一工具名寻址；按需探测上游 `tools/list` 并缓存，拒绝未知 / 歧义 / 禁用工具。
- 新增 `ToolGatewayUpstream.cs`：从工作区 `opencode.json` 加载已启用上游 MCP 服务器，支持本地 stdio（`initialize → notifications/initialized → tools/call`，结束清理进程树）与远程 Streamable HTTP（会话头、JSON/SSE）；默认 30s 超时、并发上限 4、输出 128 KB 截断。
- 支持 `notifications/cancelled` 与 `$/cancel_request` 取消；stdout 写入串行化；`tool_invoke` 返回 MCP `CallToolResult` 兼容内容块、`structuredContent` 与截断标记；错误统一转 `isError` 结果不崩溃。
- CLI 新增 `--invoke-timeout-ms`、`--max-invoke-output`、`--max-concurrent-invokes`；Tool Hub 网关说明同步更新；新增 Fake MCP Server 测试夹具与网关转发 / 限流 / 取消测试。

### 测试与版本
- 合计 **691 core + 286 headless UI = 977 条全部通过**；版本号升至 v2.1.0。

## v2.0.1 — 2026-12-28

### 自动更新修复：一键下载、校验并重启
- 修复 Release 未附带 `SHA256SUMS.txt` 时应用内更新失败、被迫手动前往 Releases 下载的问题：更新检查读取 GitHub Releases 资产自带的 `digest`（`sha256:...`）并优先用于校验，仅在缺失时回退下载 `SHA256SUMS.txt`。
- 设置页更新卡片提供「下载更新并自动重启」主按钮：点击后自动完成下载、SHA-256 校验、退出应用、替换 `AwaDock.exe` 并重启，无需二次点击；安装前再次校验本地更新包 SHA-256，防止下载后被替换或损坏。
- 修复更新助手重启新版本时未保留原工作目录的问题（`Start-Process -WorkingDirectory` + 启动重试 + 日志记录），失败仍恢复备份。
- 新版本 Release 同时提供 `AwaDock.exe` 与兼容旧版客户端校验逻辑的 `SHA256SUMS.txt`。

### 设置页面分类标签
- 设置弹窗改为左侧分类导航 + 右侧内容区：外观与界面（主题 / 语言 / 布局）、工作区与 Agent（工作区 / 后端 / ACP）、模型与账户、软件更新、快捷键、关于。
- 各分类面板保持状态驱动切换与完整中英文文案；侧栏更新提示会直接打开「软件更新」分类。

### 验证
- 新增更新摘要解析、一键更新安装、设置标签分类等测试。
- 合计 **667 core + 266 headless UI = 933 条全部通过**，版本号升至 v2.0.1。

## v2.0.0 — 2026-12-28

### 真实产品工作台：清理桌面端演示数据与修复窗体吸附
- 桌面端不再注入 Demo 会话、演示窗口布局、演示 Git 快照与「Demo 离线脚本」后端；首次启动或升级后使用真实项目目录（当前目录 / `--workspace` / 文件夹选择器）并自动清理历史残留的演示会话与布局。
- 桌面端新会话只绑定真实 OpenCode / Claude Code / Codex 后端；未检测到本机 CLI 时明确报错提示安装登录，不再用演示脚本代跑；浏览器预览与无头测试宿主仍按需保留离线演示宿主。
- 修复工作台内窗体拖动吸附失效：标题文字选择会抢占指针捕获导致拖动重渲染后 `pointermove / pointerup` 丢失；标题栏 / 缩放柄 / 分隔条阻止默认文本选择并补充 `user-select: none`，浮窗拖动正确持久化位置，新增真实布局管线下的拖动吸附回归测试。
- 说明：窗体吸附问题来自应用层指针捕获与文本选择冲突，AwAUI 本身提供指针捕获与原生窗口贴靠能力，无需向上游提单。

### 本地 MCP 工具网关（stdio）
- 新增 `ToolGateway` / `ToolGatewayConfig`：`AwaDock.exe tool-gateway --workspace <path>` 以 MCP stdio JSON-RPC 2.0 对外只暴露一个 `tool_search` 元工具，按工作区 Tool Hub 清单与内置能力按需检索固定工具；支持 `initialize` / `ping` / `tools/list` / `tools/call`、批量请求、错误码、响应字符上限与无反射 AOT 序列化。
- 生成可合并进 `opencode.json` 的 `mcp.awadock-tool-gateway` 配置片段（保留 `$schema` 与未知字段），Tool Hub 面板新增网关命令、配置说明与复制按钮。

### 文档 / 媒体预览
- 新增纯 C# `DocumentPreviewer`：解析 `.docx` / `.xlsx` / `.pptx` 文本内容、PDF 元数据 / 页数估算 / 可提取文本层、WAV / MP3 / FLAC / OGG / M4A 等音频与 MP4 / MOV / WebM / MKV / AVI 容器元数据（分辨率 / 时长 / 码率 / 声道 / 采样率），全程只读、限流、防 ZIP 炸弹，不执行宏或嵌入脚本。
- Files 面板新增文档 / 媒体预览卡片，显示类型、元数据与抽取文本；文本 / Markdown / 图片 / 编辑保存流程保持兼容。

### 能力库可信源与版本状态
- 新增 `CatalogTrust` / `CatalogTrustStore`：ECDSA P-256 与 RSA-PSS 目录签名校验、规范载荷计算、公钥 PEM 校验与 SHA-256 指纹、信任密钥持久化与增删、内置预签名演示目录。
- 能力库加载自定义目录时校验签名：未签名 / 未知密钥给出警告并触发安装前「确认信任」门禁，篡改或格式异常直接拒绝；扩展中心新增信任状态横幅、可信公钥管理（添加 / 移除 / 指纹）与已安装能力更新状态。

### 诊断包增强
- 诊断包支持 Markdown / JSON / ZIP 三种格式（ZIP 包含 `bundle.md`、`bundle.json`、`manifest.json` 及 SHA-256 清单），新增高熵密钥识别（带阈值与误报排除）、PEM 私钥块脱敏、分类脱敏计数展示与「保存」到本机 `文档/AwaDock/support`。
- 修复引号包裹的口令字段（如 `password="..."`）未被脱敏的问题。

### 测试与版本
- 新增 Tool Gateway、文档 / 媒体解析、目录签名与更新状态、ZIP 诊断包、拖动吸附样式与真实项目模式、可信源 UI 等测试。
- 合计 **666 core + 262 headless UI = 928 条全部通过**，版本号升至 v2.0.0。

## v1.9.0 — 2026-12-25

### 产品化品牌与文档
- README 全面改写为正式产品文档并新增英文版 `README.en.md`：去赛事化定位为「本地优先的多 Agent 编程工作台 / Local-first multi-agent coding workbench」，移除参赛、24 小时造物赛等表述；补全产品定位、下载与快速开始、功能指南、架构与技术栈、安全与隐私、构建测试、已知限制、路线图、开发说明与第三方许可。
- 应用内品牌副标题 / 页脚 / 关于 / 在线演示文案去赛事化，中英词条同步更新；关于弹窗移除致敬与赛事措辞，保留独立开源实现与 AI 协作开发说明。

### Tool Hub 工作区接入
- 新增 `ToolHubApply`：生成工作区 `.awadock/toolhub/manifest.json`（仅固定工具 + 预算 + `tool_search` 规格与指引）、`.awadock/toolhub/tool-search-spec.json` 与 `.opencode/skills/awa-tool-search/SKILL.md`（frontmatter + 延迟加载说明 + 固定工具列表）。
- 新增 `IToolHubHost` 与桌面 / 演示实现：桌面端原子写入、受管路径限制、重解析点拒绝、大小上限（manifest 256 KB / skill 32 KB / spec 32 KB）、失败回滚、状态比对（忽略时间戳与换行）、移除仅清理所有权匹配文件并清理空子目录。
- Tool Hub 面板新增「工作区接入」区：未写入 / 已写入 / 需要更新 / 不支持 / 错误状态、写入 / 更新 / 移除 / 刷新状态、已写入文件列表；固定项或预算变化后提示需要更新。

### MCP 探测增强
- `McpProtocol` 解析服务器 `capabilities`（tools / resources / prompts）、`instructions`、`resources/list` 与 `prompts/list`（游标分页、去重、畸形项跳过、数量与描述 / MIME / URI 裁剪上限）。
- 桌面探测按声明的能力调用额外列表，方法不存在 / 失败作为非致命部分提示；演示宿主 `context7` / `filesystem` 返回 3 资源 + 2 提示与完整能力标志。
- 扩展面板探测行新增能力摘要（工具·资源·提示计数）与提示说明，展开详情新增工具 / 资源 / 提示页签及资源 / 提示条目。

### 诊断包导出
- 新增 `SupportBundle`：生成脱敏的 Markdown / JSON 诊断包（应用 / 宿主 / 系统架构 / 工作区 / 语言摘要，会话 / 归档 / MCP / Skills / Plugins / 能力库 / Tool Hub / 后端计数，日志级别统计，最近 20 条错误与警告，最多 200 条有界日志）。
- 额外脱敏：复用凭据脱敏并移除 PEM 私钥块、掩码 Windows / macOS / Linux 用户目录用户名；限制总长 120,000 字符、单条详情 2,000 字符，裁剪在 Markdown 与 JSON 中明确标注。
- 诊断日志面板新增「导出诊断包」按钮与 Markdown / JSON 预览、复制、关闭、错误态；与既有导出预览互斥。

### 质量与版本
- 新增 14 个诊断包 Core 测试 + 3 个 UI 测试、6 个 MCP 协议 Core 测试 + 4 个 UI 测试、9 个 Tool Hub 工作区接入 Core 测试 + 4 个 UI 测试。
- 合计 **657 core + 253 headless UI = 910 条全部通过**，版本号升至 v1.9.0。

## v1.8.0 — 2026-12-25

### 按需能力接入：能力库（参考 Magpie Library 下载能力接入）
- 新增 `CapabilityLibrary`：能力目录 / 能力包模型与校验（MCP / Skill / Plugin / Bundle，最多 200 包、48 位十六进制 SHA-256、标签 / 描述裁剪、路径与保留名 / 忽略目录 / 重解析点防护）、搜索过滤、安装 / 卸载计划与 `opencode.json` 变更、安装清单 `<workspace>/.awadock/capabilities.json` 序列化。
- 新增可选 `ICapabilityLibraryHost`：桌面端仅 HTTPS 加载目录与下载（重定向 ≤3、8 秒超时、目录 ≤1 MB、包 ≤2 MB、文件 ≤1 MB、每包 ≤16 文件、目录声明总量 ≤10 MB），下载前强制 SHA-256 校验，临时文件 + 原子移动写入，任意失败回滚文件 / `opencode.json` / 清单；卸载只移除清单记录文件与仍匹配的 MCP 配置。演示端内存同步扩展状态并提供失败包用于测试。
- 扩展中心新增「能力库」页签：内置 7 个离线能力包与自定义目录 URL、搜索与类型过滤、包卡片（名称 / 版本 / 作者 / 标签 / 大小 / SHA 提示 / 安装状态）、下载进度、安装 / 更新 / 卸载、错误与安全说明。

### Agent 工具过多治理：工具索引（Tool Hub）
- 新增 `ToolHub` 纯逻辑：聚合内置本地能力、已探测 MCP 工具、Skills、Plugins（去重、最多 500 条、描述 240 字裁剪与脱敏）；分隔符 / 驼峰感知分词与中文子串匹配；名称精确 / 前缀 / 子串 / 来源 / 标签 / 描述分层评分；Top-K（默认 20 上限 100）；固定预算（默认 12，范围 1–50，持久化 `awadock.toolhub.v1`）。
- 清单导出：仅导出固定工具并附 `tool_search` 使用指引、预算估算与裁剪（Markdown 有效截断 / JSON 始终合法），另提供 OpenAI 风格 `tool_search` 工具规格 JSON。
- 右侧栏新增「工具索引」面板（栏位顺序：改动 / Git / 文件 / 扩展 / 工具索引 / Agent Hub / Token / 终端，共 8 项）：汇总、预算步进、固定芯片、搜索与类型过滤、评分与匹配字段、固定 / 取消固定、Markdown / JSON 预览与复制。

### 国际化面板全覆盖
- 词条表由 328 扩展至 **1014** 条 zh-CN / en-US 全量对齐词条；Files / Git / TimeTravel / Diagnostics / Terminal / Profiles（账户、角色、模型、校验）/ Usage / Agents / Changes / ChatPane 面板与主要 Toast 全部接入 `Store.T` / `FormatT`，以及角色 / 认证 / 思考强度 / 模式 / 日志级别标签本地化；默认 zh-CN 输出保持逐字不变。
- 补齐此前空置的面板本地化测试：18 个代表性面板键双语存在 + 表对齐 + 英文 / 中文运行时切换断言。

### 质量与版本
- 新增 58 个能力库 Core 测试 + 6 个 UI 测试、21 个 Tool Hub Core 测试 + 7 个 UI 测试、19 个面板本地化 Core 测试 + 5 个 UI 测试。
- 合计 **628 core + 242 headless UI = 870 条全部通过**，版本号升至 v1.8.0。

## v1.7.0 — 2026-12-25

### 审核与安全加固（v1.6.0 全面审核）
- 独立审核并修复 12 项问题：ACP `fs/read_text_file` 参数释放后访问 / mapper 线程竞争 / 重解析点与 ADS 路径逃逸 / 4 MB 上限；Time Travel 路径白名单、重解析点拒绝、读取上限、`C:\` 根路径归一化、持久化隐藏条目偏移修正；更新下载 HTTPS 强制与 512 MB 上限；桌面外链仅 http/https；Git 提交摘要含失败词误判；Diff hunk 内 `--`/`++` 误判文件头；模型配置回退持久化、部分失败计数与并发互斥；诊断日志凭据脱敏；快照删除竞态与孤儿清理。
- 追加修复审核 Deferred 项：删除运行中会话不再提前释放 CTS 并由 `RunTurnAsync` 统一回收，删除后不再产出孤儿通知/快照；Time Travel 备份按会话保留最近 20 份；`MainView.OpenLink` 仅允许 http/https。
- 审核报告输出至 `C:\Users\Administrator\Desktop\AICoding\awa-dock\audit-v1.6.0.md`。

### 工作区文件操作与多标签编辑器
- 新增 `WorkspaceOperations`（新建 / 重命名 / 删除路径校验、Windows 保留名 / ADS / 重解析点防护、版本冲突判断、副本命名建议）与可选 `IWorkspaceOpsHost`：桌面端创建 / 重命名 / 删除文件、带版本校验写入（Ok / Conflict / Error）；演示端完整内存实现。
- `FilesPanel` 新增多标签 `OpenFileTabs`（独立草稿、脏点、关闭确认）、新建 / 重命名 / 删除内联表单、冲突横幅（重新加载磁盘版本 / 覆盖保存 / 继续编辑）、错误与忙碌态。

### MCP 真实探测与工具发现
- 新增 `McpProtocol`：JSON-RPC 构建 / 解析、`initialize → notifications/initialized → tools/list` 分页、SSE 解析、环境变量展开、结果脱敏裁剪与上限。
- 新增 `IMcpProbeHost` 与桌面 / 演示实现：本地 stdio 无 shell 启动、UTF-8、6 秒超时、进程树清理；远程 Streamable HTTP（会话头、JSON / SSE、2 MB 上限）；演示端确定性模拟。
- 扩展面板：每项探测 / 重试、探测全部（最多 8 个启用项顺序执行）、状态徽标、耗时、工具列表展开、配置变更与重载自动失效。

### 国际化基础与中英切换
- 新增 `Localization` 词条表（328 条 zh-CN / en-US 全量对齐 + 占位符一致性测试）与 `AppStore.Localization`（`awadock.lang.v1` 持久化、规范化与回退）。
- 设置弹窗新增「语言 / Language」切换；外壳、标题栏、布局、侧栏、命令面板（27 个命令）、会话对话框与设置弹窗全部本地化，默认 zh-CN 文案保持不变。

### 质量与版本
- 新增 49 个文件操作 Core 测试 + 11 个 UI 测试、14 个 MCP 协议 Core 测试 + 7 个 UI 测试、20 个本地化 Core 测试 + 9 个 UI 测试、25 个审核回归 Core 测试 + 4 个 UI 测试、1 个 Deferred 回归测试。
- 合计 **530 core + 224 headless UI = 754 条全部通过**，版本号升至 v1.7.0。

## v1.6.0 — 2026-12-24

### 统一模型与账户中心
- 新增 `AwaDock.Core/ModelProfiles.cs`：供应商预设（OpenCode / Claude Code / Codex / Anthropic / OpenAI / DeepSeek / Ollama / 自定义）、账户（CLI 登录 / OAuth / 环境变量引用，只存变量名不存明文密钥）、按角色（主对话 / 规划 / 子 Agent / 提交）的模型档案与 ACP 配置映射；AOT 源生成 JSON。
- 新增 `AppStore.Profiles` 与设置弹窗「模型与账户」区：账户 / 档案增删改、角色默认、重置默认、应用到当前会话；真实 ACP 会话复用 `session/set_config_option`，演示会话更新模型显示并提示。
- 账户引用守卫：仍被档案引用的账户禁止删除 / 变更供应商。

### 扩展中心（MCP / Skills / Plugins）
- 新增 `AwaDock.Core/ExtensionsCatalog.cs`、`IExtensionsHost` 与桌面 / 演示宿主实现：安全读写工作区 `opencode.json`（保留 `$schema` 与未知字段，原子写回、损坏 JSON 不覆盖），MCP 本地 / 远程增删启停，Plugins 增删启停，Skills 从 `.opencode/skills`、`.opencode/commands` 与全局目录发现并解析 frontmatter 与正文预览。
- 右侧栏新增「扩展」面板（栏位顺序：改动 / Git / 文件 / 扩展 / Agent Hub / Token / 终端）：MCP / Skills / Plugins 三个页签、计数、校验与错误提示、重载配置提示新会话生效；演示端提供完整内存样例。该面板仅右侧停靠，不改变 `DockEngine` 的窗口枚举。

### 诊断日志中心与系统通知
- 新增 `AwaDock.Core/DiagnosticsLog.cs`：500 条环形缓冲、单调 ID、级别 / 来源 / 关键词过滤、统计与 Markdown / JSON 导出。
- 底部面板新增「终端 / 诊断日志」页签与 `DiagnosticsPanel`：自动捕获 Toast、Agent 回合 / 权限等待、文件保存事件；支持过滤、搜索、清空、导出预览与复制、通知开关。
- 新增 `INotificationHost`：桌面端通过隐藏 PowerShell `NotifyIcon` 气泡通知（环境变量传参防注入、4 秒超时、失败安全降级），演示端记录内存通知；Agent 回合完成 / 失败触发通知，开关持久化到 `awadock.notify.enabled.v1`。

### Git 部分暂存与提交详情
- 新增 `AwaDock.Core/GitPatch.cs`：解析 unified diff（多文件 / 多 hunk / 重命名 / 二进制 / 无尾换行），重建单 hunk 补丁并限制 1 MB；PowerShell 安全 Base64 临时文件 + `git apply --cached --whitespace=nowarn`（取消暂存 `--reverse`）。
- GitPanel 文件行新增「差异 / 已暂存差异」抽屉，hunk 卡片支持「暂存此块 / 取消暂存此块」并刷新状态；提交图行可点击展开提交详情（元信息、文件统计、patch 预览）。

### 质量与版本
- 新增 49 个 Git 部分暂存 Core 测试 + 9 个 UI 测试、13 个诊断 Core 测试 + 8 个 UI 测试、12 个扩展 Core 测试 + 11 个 UI 测试、28 个模型档案 Core 测试 + 10 个 UI 测试。
- 合计 **422 core + 192 headless UI = 614 条全部通过**，版本号升至 v1.6.0。

## v1.5.0 — 2026-12-24

### Time Travel 回合快照（补齐 OMP Studio 首位差距）
- 新增 `AwaDock.Core/TimeTravel.cs`：快照模型 / 捕获策略（300 文件、单文件 256 KB、总量 8 MB）/ 文件差异计算（新增、修改、删除、未变化与行级统计）/ 恢复规则 / AOT 安全 JSON 源生成。
- 新增 `ITimeTravelHost` 与 `DesktopHostServices.TimeTravel.cs`：按工作区与会话把快照与索引落盘到 `%LOCALAPPDATA%\AwaDock\time-travel\`；恢复代码前强制把受影响文件写入备份，临时文件原子替换，拒绝跨工作区 / 跨会话快照。
- `AppStore.TimeTravel` 在每轮完成 / 取消后自动捕获快照，`ChatPane` 增加「时间旅行」入口与 `TimeTravelPanel`：快照列表、差异预览、恢复代码 / 恢复对话 / 全部恢复、手动快照、刷新、备份与错误提示；运行中的会话拒绝恢复。
- 演示宿主提供内存快照与能力说明，浏览器端同样可体验对话恢复与快照列表。

### 工作区文件编辑器与图片预览
- `WorkspaceFiles` 增加 1 MB 编辑上限、2 MB 图片上限、路径与忽略目录校验、二进制保护、内容版本（FNV-1a 64）与栅格图片检测 / Data URL 辅助。
- 新增可选 `IWorkspaceWriteHost` / `IWorkspaceMediaHost`：桌面端 UTF-8 无 BOM 原子写入，演示端支持内存内保存并即时更新列表 / 预览；`IHostServices` 接口保持兼容。
- `FilesPanel` 支持编辑 / 保存 / 取消 / 脏状态 / Ctrl+S / 切换文件未保存确认 / 刷新保留草稿 / 错误横幅，以及 PNG/JPG/GIF/WebP 等图片内联预览。

### Git 进阶：分支、Worktree、提交图
- `GitCatalog` 探针扩展：采集本地分支（上游、ahead/behind、末次提交）、`git worktree list --porcelain`、带图前缀与 refs 的最近 40 条提交。
- `GitCommands` 新增分支名校验 / 切换 / 创建、Worktree 创建 / 移除 / 清理建议，全部 PowerShell 单引号转义并拒绝选项注入。
- `GitPanel` 增加当前分支芯片、分支列表与新建表单、Worktree 列表 / 创建 / 移除 / 切换工作区、提交图图形列与 ref 标签；`AppStore.GitActions` 统一忙碌态与刷新。

### 会话管理与命令面板
- 新增 `SessionExport`（Markdown / JSON）、`SessionSearch`（跨会话标题 / 消息 / 工具输出检索，标题优先）与 `AppStore.Sessions`：重命名、删除（停止运行并取消权限）、归档 / 取消归档并持久化、导出弹窗与复制。
- 新增 `CommandPalette` / `SessionDialogs` / `SessionRow`：`Ctrl+K` 搜索、`Ctrl+Shift+P` 命令面板、`Esc` 关闭、会话行 `⋯` 菜单；命令覆盖布局、面板、主题、刷新与当前会话操作。

### 质量与版本
- 新增 59 个 Git Core 测试 + 9 个 UI 测试、9 个导出/搜索测试 + 13 个会话 UI 测试、34 个编辑 Core 测试 + 14 个编辑 UI 测试、12 个 Time Travel Core 测试 + 13 个 UI 测试。
- 合计 **320 core + 154 headless UI = 474 条全部通过**，版本号升至 v1.5.0。

## v1.4.0 — 2026-12-24

### ACP 会话控制与斜杠命令
- 解析 `session/new` / `session/resume` 返回的完整 `configOptions`（model / effort / mode）与 `available_commands_update`；新增 `session/set_config_option` 请求构建与结果解析。
- 桌面端通过短生命周期 ACP 连接恢复会话并切换配置，返回权威配置列表；切换模型时同步处理 effort 重置；配置选项随会话持久化。
- 聊天输入区新增「模型 / 思考 / 模式」配置芯片与可滚动选项面板；新增 `/` 斜杠命令按钮与输入前缀过滤建议，点击补全为 `/command ` 后作为 prompt 发送。
- 新增 `AcpConfigTests` 等测试；实测 OpenCode ACP 支持 47 个命令、配置切换在 `session/resume` 后保持。

### Git 操作面板
- 新增 `AwaDock.Core/GitCommands.cs`：PowerShell 安全引号转义、暂存 / 取消暂存 / 全部暂存 / 提交 / Fetch / Pull(`--ff-only`) / Push / 刷新命令构建与结果判定。
- 新增 `AppStore.GitActions.cs`：忙碌态、并发保护、提交草稿、结果摘要、失败提示与操作后自动刷新；浏览器演示环境阻止写入。
- `GitPanel.awaui` 增加顶部操作栏、逐文件暂存按钮、提交输入框与全部暂存 / 取消暂存、输出摘要；Apple 风格样式追加。
- 新增 `GitCommandsTests` 与 `GitActionsTests`。

### 工作区文件面板
- 新增 `AwaDock.Core/WorkspaceFiles.cs`：忽略目录、语言识别、二进制检测、工作区路径安全校验、UTF-8/BOM/Latin1 解码与 512KB 预览截断。
- `IHostServices` 增加文件列表 / 读取接口；桌面端安全枚举工作区（最多 800 文件、深度 8、跳过符号链接），浏览器端提供演示文件树。
- 新增 `AppStore.Files.cs` 与 `FilesPanel.awaui`：右侧栏「工作区文件」工具，支持路径筛选、文件列表、文本 / Markdown 预览、语言与大小、二进制 / 截断 / 错误状态。
- 新增 `WorkspaceFilesTests` 与 `FilesPanelTests`。

### 测试与版本
- 总计 **206 core + 105 headless UI = 311 条全部通过**；版本号升至 v1.4.0。

## v1.3.0 — 2026-12-24

### Apple 风格清爽配色
- 浅色「晴空」：`#f5f5f7` 页面底、`#ffffff` 面板、`#1d1d1f` 主文字、`#6e6e73` 辅助文字、系统蓝 `#0071e3` 强调；深色「午夜」：`#111112` 页面底、`#1c1c1e` / `#242426` 面板、`#f5f5f7` 主文字、`#0a84ff` 强调。
- 语义色（成功 / 警告 / 错误 / 运行）改为克制的 Apple 系统色；终端、Diff、代码块、主题预览与气泡同步更新；字体栈优先 SF Pro / PingFang SC 并保留内嵌 Noto Sans SC。
- 保持 Hallmark 约束：纯色表面、发丝线分隔、无渐变无光晕、辅助文字 ≥ 11px、焦点环与 reduced-motion 降级；主题卡片更名为「浅色晴空 / 深色午夜」。

### 应用内自动更新
- 新增 `AwaDock.Core/UpdateLogic.cs`：版本号归一化与比较（支持 `v` 前缀、2–4 段与预发布后缀）、`SHA256SUMS.txt` 解析、SHA-256 计算。
- 新增 `AwaDock.Desktop/Services/UpdateService.cs`：GitHub Releases API 检查（JsonDocument，NativeAOT 安全）、流式下载 `AwaDock.exe` 到 `%LOCALAPPDATA%\AwaDock\updates`、SHA-256 校验失败自动清理、独立 PowerShell 助手等待旧进程退出后备份 / 替换 / 重启并在失败时回滚。
- `IHostServices` 增加更新能力与检查 / 下载 / 应用 / 退出接口；浏览器端返回不支持提示并引导前往 Releases。
- `AppStore.Update.cs`：响应式更新状态、`awadock.update.auto.v1` / `awadock.update.skip.v1` 偏好、启动 3 秒后静默检查（可关闭、可跳过版本）、并发保护、下载进度与安装流程。
- 设置与关于新增「软件更新」区域：当前版本、检查更新按钮、自动检查开关、版本卡片与 Release Notes、下载进度条、下载并重启更新、跳过此版本、打开发布页；侧栏底部显示「有新版本」入口。
- 新增 `UpdateLogicTests`（13 条）与 `AutoUpdateTests`（23 条）；总计 **102 core + 75 headless UI = 177 条全部通过**。

## v1.2.0 — 2026-12-24

### 交互式 ACP 权限审批
- `AgentRunRequest` 新增可选 `PermissionHandler`；`AcpProcessClient` 解析 `session/request_permission` 的工具标题、kind、命令 / 路径 / Diff 摘要与完整选项列表并等待用户决定，取消 / 异常回退 `cancelled`。
- `ChatSession.PendingPermissions` + `AppStore.RequestPermissionAsync / ResolvePermission / CancelPendingPermissions` 管理挂起授权（支持并发、独立解析、取消令牌与回合结束清理）。
- `ChatPane` 输入区上方渲染授权卡片：按 `allow_always / allow_once / reject_*` 区分主次按钮样式，展示工具详情；点击后回传 ACP 选择。
- 无权限处理器（`--agent-check` / 无头测试）保持自动允许回退，不破坏既有 CLI 自检。

### 会话历史持久化
- 新增 `AppStore.Persistence.cs`：AOT 安全的 `System.Text.Json` 源生成持久化到偏好键 `awadock.sessions.v1`，保存会话元数据、`ExternalSessionId`、轮次、用量、全部 `ChatItem` 字段；单会话保留最近 60 条并裁剪超长文本。
- 启动时先恢复会话再裁剪 Dock 布局；`Running` 恢复为 `Idle`，真实会话不会被当成 Demo seed，序列计数器自动越过已有 ID 防止碰撞；新增会话、发送、回合结束与标题变化触发 350ms 防抖保存，退出时同步刷盘。
- 重启后继续对话会通过 `session/resume` 接回同一 OpenCode 外部会话。

### ACP 设置与连接信息
- 设置弹窗后端列表显示 `ACP` 传输徽标，Claude Code / Codex 未安装适配器时显示配置提示。
- 新增「ACP 协议连接」信息卡：`opencode acp` / JSON-RPC 2.0 over stdio / ACP v1、流式文本思考、工具调用 Diff、权限审批、session/resume、子 Agent 子会话与适配器 / 回退说明。

### 测试与版本
- 新增 `PermissionFlowTests`（9）、`SessionPersistenceTests`（6）、`AcpSettingsUiTests`（1）；总计 **73 core + 53 headless UI = 126 条全部通过**。
- 版本号升至 v1.2.0；桌面端 NativeAOT 发布与浏览器端 WebAssembly 同步更新。

## v1.1.0 — 2026-12-24

### 真正的 ACP（Agent Client Protocol v1）客户端
- 新增 `AwaDock.Core/AcpProtocol.cs`：JSON-RPC 2.0 消息构建（`initialize` / `session/new` / `session/resume` / `session/load` / `session/prompt` / `session/cancel` / 权限响应）、能力协商解析、prompt 结果与 usage 解析、`AcpSessionMapper` 状态机。
- 新增 `AwaDock.Desktop/Services/AcpAgentClient.cs`：`opencode acp` 子进程 stdio 传输，按 `method` 区分服务端请求与响应（避免 id 冲突），处理 `session/request_permission` 自动应答、`fs/read_text_file`（工作区根目录约束）、未知请求返回 JSON-RPC error。
- `session/update` 全量映射：流式文本 / 思考 delta 合并、工具调用 `tool_call` / `tool_call_update` 合并与标题刷新、ACP `diff` 内容还原 Unified Diff、`plan` 计划卡片、`usage_update` 费用增量、`session_info_update` 会话标题、`notice` 提示。
- 多轮续聊：`session/resume` 保持外部会话 id；实测 `--agent-check opencode ... --twice` 两轮记住 `PLUM-42`；`session/cancel` 取消后返回 `RESULT: CANCELLED`。
- 桌面端 OpenCode 默认走 ACP；Claude Code / Codex 检测到 `claude-agent-acp` / `claude-code-acp` / `codex-acp` 适配器时自动切换 ACP，否则保留 JSONL 回退；`AWADOCK_LEGACY_CLI=1` 可强制回退。

### 真实子 Agent 会话跟踪
- 初始化声明 `clientCapabilities._meta["opencode/child-session-updates"]=true`，接收 `opencode/session/child_update` 自定义通知。
- 子会话 `created / running / completed` 状态、`agent_message_chunk`、子工具调用与输出聚合为 `SubagentUpdate` 事件，渲染为子 Agent 卡片并进入 Agent Hub；父会话 `tool_call(name=subagent)` 不再重复生成卡片，而是把 description / prompt 关联到子会话。
- prompt 响应早于子 Agent 完成时，`WaitForQuiescenceAsync` 继续读取迟到通知与父会话续写，直到子会话 idle 且输出安静后再结束本轮。

### 默认后端与体验修复
- 修复桌面端 `--fresh` / 首次启动默认停在 Demo 的问题：无偏好时默认 OpenCode（ACP）；后端偏好键升级为 `awadock.backend.v2`，旧版保存的 Demo 偏好不再锁死新会话。
- `SessionInit` 更新模型显示名（取模型 id 末段），`SessionTitle` 同步侧栏与窗口标题；`AgentEvent` 新增 `SubagentUpdate / SessionTitle / Notice` 与 `Delta / State / Meta` 字段。
- 新增 `AcpProtocolTests`（13 条）与 `AgentFlowTests`（6 条）；测试总数 73 core + 28 headless UI = 101 条全部通过。

## v1.0.1 — 2026-12-24

### Hallmark 去 AI 味视觉重构（Drafting table）
- 双主题重做：浅色「纸面」(`#eef0ed` / 面板 `#fdfefd`) 与深色「夜墨」(`#101211`)，统一为低饱和暖灰纸面 + 单一松绿信号色 `#1f6b52` / `#61bd98`。
- 去除全部渐变按钮、彩色光晕、玻璃拟态与装饰性点阵背景；十一组会话强调色收束为同一松绿信号，只保留状态语义色（成功 / 警告 / 错误 / 运行）。
- 统一圆角刻度（卡片与窗口 8–10px，控件 5–7px），标题字重降到 600–700，辅助文字最小 11px（原 8.5–10px 多处抬升），中文可读性更好。
- 去掉模板标点：标题栏副标题改为句首大写说明；会话元信息、窗口副标题、设置项文案中的「·」分隔改为留白或逗号；终端去掉手绘红黄绿灯；Markdown 代码块去掉装饰性圆点。
- 交互可访问性：补齐 `[role="button"]` / 输入框 `:focus-visible` 轮廓（2px 松绿环），并增加 `prefers-reduced-motion` 动画降级。
- 设置弹窗的布局按钮修复为横向自动宽度；同步重拍 `docs/assets` 桌面端全部截图。

## v1.0.0 — 2026-12-24

首个完整版本（AwAUI 24 小时 AI 造物赛参赛作品）。

### 工作台与停靠布局
- 新增纯 C# 不可变停靠引擎 `DockEngine`：`DockState` 快照（布局模板、槽位、浮窗矩形、Z 序、分屏比例），支持 7 种模板（单窗 / 左右 / 上下 / 三列 / 左一右二 / 左二右一 / 四宫格）。
- 浮窗拖动、右下角缩放（最小 26%×24%）、从分屏标题栏拖出为浮窗、四角 72px / 左右 24px / 顶部 20px 吸附判定与半透明落点预览。
- 吸附重排时保留原有舞台窗口（放不下的回落为浮窗并保留原格矩形，不丢窗口）；最小化恢复优先回原格；关闭只关闭视图、会话保留。
- 分屏线拖动调整列 / 行比例（22%–78%）；「整理」按可见窗口数自动套用最佳模板。
- 布局、主题、后端、工作区与焦点会话自动持久化到 `Platform.Preferences`；`DockJson` 源生成序列化 + `Normalize` 修复损坏数据。
- 真实鼠标拖拽吸附与点击在桌面端实机验证（`tools/ui-drag-test.ps1`）。

### Agent 运行时与对话流
- 接入三种真实本机 CLI 后端：OpenCode（`run --format json`，含 `--session` 续聊）、Claude Code（`-p --output-format stream-json`，含 `--resume`）、Codex（`exec --json`）；自动探测 `PATH`，缺失时回退离线演示并提示。
- 统一事件模型 `AgentEvent` 与 `ToolPresenter` 工具归一化（读取 / 编辑 / 写入 / 命令 / 搜索 / 查找 / 子 Agent / 联网 / 计划 / 其它），自动从 `old_string/new_string`、`content`、`apply_patch`、Codex `file_change` 提取 Diff 与增删行数。
- 对话流渲染：用户气泡、Markdown（`MarkdownLite`：标题 / 列表 / 表格 / 代码块 / 引用 / 粗斜体 / 行内代码 / 分隔线）、思考过程块、工具卡片（命令 + 输出 / 带行号 Unified Diff / 子 Agent 卡片）、错误与通知、运行中动效；自动滚动到底部且不打断已有上下文。
- 真实会话 / 演示会话的 Token 与成本累加（OpenCode `step_finish.tokens/cost`、Claude `result.usage/total_cost_usd`、Codex `turn.completed.usage`）。
- 新增真实 OpenCode 端到端自检模式：`AwaDock.exe --agent-check opencode`。

### 工具面板
- **Changes**：按文件聚合当前焦点会话的编辑 / 写入 Diff、增删行数与编辑次数，可折叠展开。
- **Git**：解析 `git status --porcelain=v2 --branch`、`git diff`、`git log`，展示分支 / upstream / ahead-behind、文件状态、Diff 与最近提交；浏览器端显示演示快照。
- **Agent Hub**：主 Agent + 子 Agent 状态卡片（工具次数、请求数、Token、耗时）与本机后端列表 / 设为默认。
- **Token 用量**：当前会话总览、五类 Token 堆叠占比条、耗时与成本、会话 Token 排行。
- **命令面板**：暗色终端面板，PowerShell 执行工作区命令并实时回流；`git` 命令后自动刷新 Git 面板。
- 右侧工具面板均可弹出为浮窗并参与吸附 / 分屏；底部命令面板与右侧 Dock 可折叠。

### 产品化与跨端
- 「晨雾 Glass / 石墨 Nightshift」双主题、按会话 / 工具着色的窗口强调色、手写 24×24 线性图标集、内嵌 Noto Sans SC Medium。
- 设置与关于弹窗（主题卡片、布局、恢复默认、工作区选择、后端管理、快捷键、AI 声明、链接）、Toast、空舞台入口、启动参数 / 浏览器 URL 直达视图（`--fresh`、`--scene`、`--tool`、`--dark`、`--size` 等）。
- Desktop（NativeAOT 单文件 14.56 MB）+ Browser（WebAssembly 离线演示）共享同一 UI 核心；GitHub Pages 在线试玩与便携版 Release。
- 测试：60 条 Core 单元测试 + 22 条 AwAUI.Headless 集成测试，全部通过。
