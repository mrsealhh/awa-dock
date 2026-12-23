# Third-Party Notices

AwaDock 是原创的纯 C# 桌面 + 浏览器工作台（MIT），不是任何现有项目的 Fork 或代码搬运。
以下列出运行时依赖、随包分发的第三方资源，以及设计灵感来源：

## 运行时 / 构建依赖（NuGet，MIT）

| 组件 | 版本 | 用途 | 许可 |
| --- | --- | --- | --- |
| [AwAUI](https://github.com/AwAUI/AwAUI)（`AwAUI`、`AwAUI.Markup`、`AwAUI.Shadcn`、`AwAUI.Tailwind`、`AwAUI.Desktop.App`、`AwAUI.Browser.App`、`AwAUI.Headless`、`AwAUI.DevTools`、`AwAUI.Icons.Lucide`） | 0.3.8 | 纯 C# 跨平台 UI 引擎、Markup 编译器、设计令牌、无头测试、DevTools | MIT |

NuGet 包本身的许可与版权归其作者所有。

## 字体

- **Noto Sans SC Medium**（GB2312 常用字子集，随桌面端内嵌、浏览器端 `wwwroot/fonts` 分发）  
  Copyright 2014-2021 Adobe (http://www.adobe.com/)，SIL Open Font License 1.1（见 `src/AwaDock.Browser/wwwroot/fonts/OFL.txt`）。

## 图标

- `src/AwaDock/Components/AppIcon.awaui` 中的 24×24 线性图标路径为手写 SVG，风格参考 [Lucide](https://lucide.dev/)（ISC License）与 Feather（MIT）。图标文件本身随仓库以 MIT 授权。

## 设计灵感与致谢

- **[OMP Studio](https://github.com/the-snowpear/omp-studio)**（MIT，作者 the-snowpear）  
  AwaDock 的「窗口化可摆放工作台」交互概念致敬 OMP Studio：多会话窗口、应用内浮窗、拖动到边缘 / 四角吸附、标签胶囊最小化、按任务摆放布局。
  AwaDock **未复制或修改** OMP Studio 的任何源码、Electron/React 产物、Runtime overlay 或图像资源；全部界面、布局引擎、事件解析器与演示数据均为本仓库独立编写的 C# / AwAUI 实现。

- **OpenCode**（`opencode run --format json`）、**Claude Code**（`claude -p --output-format stream-json`）、**Codex**（`codex exec --json`）  
  AwaDock 桌面端通过本机已安装的 CLI 调用这些工具，解析其标准输出 JSONL 事件；不包含、不重新分发它们的二进制或登录凭据。相关商标归各自权利人所有。

## 演示数据

`src/AwaDock.Core/DemoCatalog.cs` 中的会话记录、工具调用、Diff、Token 与成本均为虚构演示数据，
用于展示界面与交互流程；不代表任何真实项目、账号或计费。
