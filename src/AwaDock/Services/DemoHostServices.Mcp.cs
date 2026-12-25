using System;
using System.Collections.Generic;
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
        new("explain-library", "解释文档库", "概括指定文档库的用途与常用 API", 2),
        new("compare-versions", "版本对比", "对比两个版本之间的迁移要点", 2),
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
        new("summarize-file", "汇总文件", "读取并概括指定文件内容", 1),
        new("find-todos", "查找待办", "在目录中搜索 TODO / FIXME 标记", 1),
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
}
