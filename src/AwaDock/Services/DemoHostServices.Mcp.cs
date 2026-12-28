using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>
/// 演示 / 浏览器宿主的 MCP 探测：不启动进程、不访问网络，按服务器名称与类型返回确定性的模拟结果。
/// 名称包含 broken / fail → Error；包含 timeout → Timeout；已禁用 → Disabled；
/// context7 → 4 个 Context7 样例工具 + 3 个资源 + 2 个提示；filesystem → 4 个文件系统样例工具 + 3 个资源 + 2 个提示；
/// 其余返回 4 个通用样例工具（仅声明 tools 能力）。
/// </summary>
public sealed partial class DemoHostServices : IMcpProbeHost
{
    public const int DemoProbeDelayMs = 30;

    const string DemoContext7Instructions = "Context7 样例服务器：先用 resolve-library-id 解析文档库，再用 get-library-docs 按主题读取文档片段。";
    const string DemoFilesystemInstructions = "文件系统样例服务器：资源对应工作区文件，提示用于常见的文件汇总与检索任务。";

    static readonly McpServerCapabilities DemoFullCapabilities = new(true, true, true);

    static readonly IReadOnlyList<McpToolInfo> DemoContext7Tools =
    [
        new("resolve-library-id", "把库名解析为 Context7 兼容的 library ID"),
        new("get-library-docs", "按 library ID 获取指定主题的文档片段"),
        new("search-docs", "在已索引文档中搜索关键词"),
        new("list-libraries", "列出可用的文档库"),
    ];

    static readonly IReadOnlyList<McpResourceInfo> DemoContext7Resources =
    [
        new("context7://docs/react", "React 文档", "React", "React 官方文档索引与 Hooks 参考", "text/markdown"),
        new("context7://docs/dotnet", ".NET 文档", ".NET", "C# 语言与 ASP.NET Core 参考", "text/markdown"),
        new("context7://libraries", "文档库清单", "Libraries", "已索引的库 ID 与可用主题", "application/json"),
    ];

    static readonly IReadOnlyList<McpPromptInfo> DemoContext7Prompts =
    [
        new("explain-library", "解释文档库", "概括指定文档库的用途与常用 API", 2,
            [new("libraryId", "文档库 ID，如 react", true), new("version", "版本或主题（可选）", false)]),
        new("compare-versions", "版本对比", "对比两个版本之间的迁移要点", 2,
            [new("from", "起始版本", true), new("to", "目标版本", true)]),
    ];

    static readonly IReadOnlyList<McpToolInfo> DemoFilesystemTools =
    [
        new("read_file", "读取工作区文件内容（只读文本）"),
        new("write_file", "写入或覆盖工作区文件内容"),
        new("list_directory", "列出目录中的文件与子目录"),
        new("search_files", "按名称模式递归搜索文件"),
    ];

    static readonly IReadOnlyList<McpResourceInfo> DemoFilesystemResources =
    [
        new("file:///workspace/README.md", "README.md", "工作区说明", "工作区根目录的说明文档", "text/markdown"),
        new("file:///workspace/opencode.json", "opencode.json", "OpenCode 配置", "当前工作区的扩展配置", "application/json"),
        new("file:///workspace/src", "src", "源码目录", "工作区源码目录列表", "inode/directory"),
    ];

    static readonly IReadOnlyList<McpPromptInfo> DemoFilesystemPrompts =
    [
        new("summarize-file", "汇总文件", "读取并概括指定文件内容", 1,
            [new("path", "工作区相对路径，如 README.md", true)]),
        new("find-todos", "查找待办", "在目录中搜索 TODO / FIXME 标记", 1,
            [new("directory", "要搜索的目录（可选）", false)]),
    ];

    static readonly IReadOnlyList<McpToolInfo> DemoRemoteTools =
    [
        new("remote_status", "查询模拟远程 MCP 服务状态"),
        new("remote_lookup", "按关键字查询模拟远程数据"),
        new("remote_summarize", "汇总查询结果并返回摘要"),
        new("remote_health", "返回模拟远程服务健康检查结果"),
    ];

    static readonly IReadOnlyList<McpToolInfo> DemoLocalTools =
    [
        new("local_echo", "回显输入文本，用于连通性检查"),
        new("get_time", "返回当前模拟时间"),
        new("list_resources", "列出本地模拟资源"),
        new("fetch_resource", "读取指定的模拟资源"),
    ];

    public async Task<McpProbeResult> ProbeMcpAsync(McpServer server, CancellationToken ct)
    {
        string name = (server?.Name ?? string.Empty).Trim();
        string transport = string.Equals((server?.Transport ?? string.Empty).Trim(), "remote", StringComparison.OrdinalIgnoreCase) ? "remote" : "local";
        var now = DateTimeOffset.Now;
        if (server is null)
            return McpProtocol.CreateFailure(name, transport, McpProbeStatus.Error, "MCP 配置为空", 0, now);
        if (!server.Enabled)
            return McpProtocol.DisabledResult(server.Name, transport, now);
        if (ct.IsCancellationRequested)
            return McpProtocol.CreateFailure(server.Name, transport, McpProbeStatus.Error, "探测已取消", 1, now);
        try
        {
            await Task.Delay(DemoProbeDelayMs, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return McpProtocol.CreateFailure(server.Name, transport, McpProbeStatus.Error, "探测已取消", 1, DateTimeOffset.Now);
        }

        string lower = name.ToLowerInvariant();
        if (lower.Contains("timeout", StringComparison.Ordinal))
        {
            string detail = "模拟探测超时（" + (McpProtocol.DefaultTimeoutMs / 1000) + " 秒）";
            return McpProtocol.CreateFailure(server.Name, transport, McpProbeStatus.Timeout, detail, McpProtocol.DefaultTimeoutMs, DateTimeOffset.Now);
        }
        if (lower.Contains("broken", StringComparison.Ordinal) || lower.Contains("fail", StringComparison.Ordinal))
        {
            string error = transport == "remote"
                ? "模拟探测失败：无法连接远程服务 " + McpProtocol.SanitizeText(server.Url, 120)
                : "模拟探测失败：无法启动本地命令 " + McpProtocol.SanitizeText(server.Command is { Count: > 0 } ? server.Command[0] : server.Name, 80);
            return McpProtocol.CreateFailure(server.Name, transport, McpProbeStatus.Error, error, DemoProbeDelayMs, DateTimeOffset.Now);
        }

        if (transport == "remote")
        {
            string urlError = ExtensionsCatalog.ValidateUrl(server.Url);
            if (urlError.Length > 0)
                return McpProtocol.CreateFailure(server.Name, transport, McpProbeStatus.Error, urlError, DemoProbeDelayMs, DateTimeOffset.Now);
            bool context7 = lower.Contains("context7", StringComparison.Ordinal);
            if (context7)
            {
                return McpProtocol.CreateSuccess(
                    server.Name,
                    transport,
                    McpProtocol.ProtocolVersion,
                    "context7-mcp",
                    "demo-1.0",
                    DemoContext7Tools,
                    DemoContext7Tools.Count,
                    DemoContext7Resources.Count,
                    DemoProbeDelayMs,
                    DateTimeOffset.Now,
                    capabilities: DemoFullCapabilities,
                    instructions: DemoContext7Instructions,
                    promptsCount: DemoContext7Prompts.Count,
                    resources: DemoContext7Resources,
                    prompts: DemoContext7Prompts,
                    resourcePages: 1,
                    promptPages: 1);
            }
            return McpProtocol.CreateSuccess(
                server.Name,
                transport,
                McpProtocol.ProtocolVersion,
                server.Name,
                "demo-1.0",
                DemoRemoteTools,
                DemoRemoteTools.Count,
                0,
                DemoProbeDelayMs,
                DateTimeOffset.Now,
                capabilities: McpServerCapabilities.ToolsOnly);
        }

        string commandError = ExtensionsCatalog.ValidateCommand(server.Command);
        if (commandError.Length > 0)
            return McpProtocol.CreateFailure(server.Name, transport, McpProbeStatus.Error, commandError, DemoProbeDelayMs, DateTimeOffset.Now);
        bool filesystem = lower.Contains("filesystem", StringComparison.Ordinal);
        if (filesystem)
        {
            return McpProtocol.CreateSuccess(
                server.Name,
                transport,
                McpProtocol.ProtocolVersion,
                "filesystem-mcp",
                "demo-1.0",
                DemoFilesystemTools,
                DemoFilesystemTools.Count,
                DemoFilesystemResources.Count,
                DemoProbeDelayMs,
                DateTimeOffset.Now,
                capabilities: DemoFullCapabilities,
                instructions: DemoFilesystemInstructions,
                promptsCount: DemoFilesystemPrompts.Count,
                resources: DemoFilesystemResources,
                prompts: DemoFilesystemPrompts,
                resourcePages: 1,
                promptPages: 1);
        }
        return McpProtocol.CreateSuccess(
            server.Name,
            transport,
            McpProtocol.ProtocolVersion,
            server.Name,
            "demo-1.0",
            DemoLocalTools,
            DemoLocalTools.Count,
            0,
            DemoProbeDelayMs,
            DateTimeOffset.Now,
            capabilities: McpServerCapabilities.ToolsOnly);
    }

    public async Task<McpResourceReadResult> ReadMcpResourceAsync(McpServer server, string uri, CancellationToken ct)
    {
        string target = (uri ?? string.Empty).Trim();
        if (server is null) return McpResourceReadResult.Failure("MCP 配置为空");
        if (!server.Enabled) return McpResourceReadResult.Failure("MCP 已禁用，无法访问");
        if (target.Length == 0) return McpResourceReadResult.Failure("资源 URI 不能为空");
        if (ct.IsCancellationRequested) return McpResourceReadResult.Failure("读取资源已取消");
        try
        {
            await Task.Delay(DemoProbeDelayMs, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return McpResourceReadResult.Failure("读取资源已取消");
        }
        string lower = (server.Name ?? string.Empty).ToLowerInvariant();
        if (lower.Contains("timeout", StringComparison.Ordinal))
            return McpResourceReadResult.Failure("读取资源超时（" + (McpProtocol.DefaultTimeoutMs / 1000) + " 秒）");
        if (lower.Contains("broken", StringComparison.Ordinal) || lower.Contains("fail", StringComparison.Ordinal))
            return McpResourceReadResult.Failure("模拟读取资源失败：" + McpProtocol.SanitizeText(target, 80));

        string mime = "text/plain";
        string text;
        if (target == "context7://docs/react")
        {
            mime = "text/markdown";
            text = "# React 文档\n\n- Hooks 参考：useState / useEffect / useContext\n- 并发渲染与 Suspense\n- 示例：const [count, setCount] = useState(0);";
        }
        else if (target == "context7://docs/dotnet")
        {
            mime = "text/markdown";
            text = "# .NET 文档\n\n- C# 语言特性与 LINQ\n- ASP.NET Core 中间件与依赖注入\n- 示例：var app = WebApplication.CreateBuilder(args);";
        }
        else if (target == "context7://libraries")
        {
            mime = "application/json";
            text = "{\"libraries\":[{\"id\":\"react\",\"topics\":[\"hooks\",\"suspense\"]},{\"id\":\"dotnet\",\"topics\":[\"linq\",\"aspnetcore\"]}]}";
        }
        else if (target == "file:///workspace/README.md")
        {
            mime = "text/markdown";
            text = "# AwaDock 工作区\n\n这是演示工作区的 README 文件，用于展示 MCP 资源读取结果。";
        }
        else if (target == "file:///workspace/opencode.json")
        {
            mime = "application/json";
            text = "{\"$schema\":\"https://opencode.ai/config.json\",\"mcp\":{\"context7\":{\"type\":\"remote\"}}}";
        }
        else if (target == "file:///workspace/src")
        {
            mime = "text/plain";
            text = "README.md\nopencode.json\nsrc/\n  main.cs";
        }
        else
        {
            text = "模拟资源内容：" + target;
        }
        var content = new McpResourceContent(target, mime, text, false, false, Encoding.UTF8.GetByteCount(text));
        return new McpResourceReadResult([content], string.Empty);
    }

    public async Task<McpPromptResult> GetMcpPromptAsync(McpServer server, string promptName, IReadOnlyDictionary<string, string>? arguments, CancellationToken ct)
    {
        string name = McpProtocol.SanitizeText(promptName, McpProtocol.MaxCapNameChars);
        if (server is null) return McpPromptResult.Failure("MCP 配置为空");
        if (!server.Enabled) return McpPromptResult.Failure("MCP 已禁用，无法访问");
        if (name.Length == 0) return McpPromptResult.Failure("提示名称不能为空");
        if (ct.IsCancellationRequested) return McpPromptResult.Failure("获取提示已取消");
        try
        {
            await Task.Delay(DemoProbeDelayMs, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return McpPromptResult.Failure("获取提示已取消");
        }
        string lower = (server.Name ?? string.Empty).ToLowerInvariant();
        if (lower.Contains("timeout", StringComparison.Ordinal))
            return McpPromptResult.Failure("获取提示超时（" + (McpProtocol.DefaultTimeoutMs / 1000) + " 秒）");
        if (lower.Contains("broken", StringComparison.Ordinal) || lower.Contains("fail", StringComparison.Ordinal))
            return McpPromptResult.Failure("模拟获取提示失败：" + name);

        string Arg(string key, string fallback) =>
            arguments is not null && arguments.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
                ? McpProtocol.SanitizeText(value, 120)
                : fallback;
        string description;
        string userText;
        string assistantText;
        switch (name)
        {
            case "explain-library":
                description = "概括指定文档库的用途与常用 API";
                userText = "请解释文档库 " + Arg("libraryId", "react") + (Arg("version", "").Length > 0 ? "（版本/主题：" + Arg("version", "") + "）" : string.Empty);
                assistantText = "这是一个模拟文档库说明：包含核心概念、常用 API 与推荐阅读顺序。";
                break;
            case "compare-versions":
                description = "对比两个版本之间的迁移要点";
                userText = "请对比版本 " + Arg("from", "1.0") + " 到 " + Arg("to", "2.0") + " 的迁移要点";
                assistantText = "破坏性变更：配置字段重命名；建议先升级依赖再更新调用方。";
                break;
            case "summarize-file":
                description = "读取并概括指定文件内容";
                userText = "请概括文件 " + Arg("path", "README.md");
                assistantText = "该文件是工作区说明文档，包含项目简介与目录结构。";
                break;
            case "find-todos":
                description = "在目录中搜索 TODO / FIXME 标记";
                userText = "请在目录 " + Arg("directory", "src") + " 中查找 TODO / FIXME";
                assistantText = "找到 2 处待办：src/main.cs（TODO: 补充错误处理）、src/util.cs（FIXME: 清理缓存）。";
                break;
            default:
                description = "模拟提示结果";
                var keys = new List<string>();
                if (arguments is not null)
                    foreach (var key in arguments.Keys) keys.Add(key + "=" + (arguments[key] ?? string.Empty));
                keys.Sort(StringComparer.Ordinal);
                userText = "执行提示 " + name + (keys.Count > 0 ? "（" + string.Join(", ", keys) + "）" : string.Empty);
                assistantText = "这是模拟服务器返回的提示内容。";
                break;
        }
        var messages = new List<McpPromptMessage>
        {
            new("user", userText),
            new("assistant", assistantText),
        };
        return new McpPromptResult(description, messages, false, string.Empty);
    }
}
