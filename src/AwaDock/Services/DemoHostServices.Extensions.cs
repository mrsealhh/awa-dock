using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>
/// 演示 / 浏览器宿主的扩展中心实现：使用内存中的示例 MCP / Skills / 插件，
/// 所有增删与开关仅修改当前宿主实例的内存状态，不会写入本机文件或启动进程。
/// </summary>
public sealed partial class DemoHostServices : IExtensionsHost
{
    sealed class DemoExtensionsState
    {
        public List<McpServer> McpServers { get; } = new();
        public List<ExtensionSkill> Skills { get; } = new();
        public List<ExtensionPlugin> Plugins { get; } = new();
        public bool Initialized { get; set; }
        public string ConfigPath { get; set; } = string.Empty;
    }

    readonly object _extLock = new();
    readonly Dictionary<string, DemoExtensionsState> _extStates = new(StringComparer.OrdinalIgnoreCase);

    static string ExtWorkspaceKey(string? workspace) =>
        WorkspaceFiles.ToDisplayPath(string.IsNullOrWhiteSpace(workspace) ? string.Empty : workspace);

    DemoExtensionsState GetOrCreateExtState(string? workspace, string? defaultWorkspace)
    {
        string ws = string.IsNullOrWhiteSpace(workspace) ? (defaultWorkspace ?? DefaultWorkspace) : workspace!;
        string key = ExtWorkspaceKey(ws);
        if (!_extStates.TryGetValue(key, out var state))
        {
            state = CreateDemoExtState(ws);
            _extStates[key] = state;
        }
        return state;
    }

    static DemoExtensionsState CreateDemoExtState(string ws)
    {
        var state = new DemoExtensionsState
        {
            Initialized = true,
            ConfigPath = ExtensionsCatalog.ConfigPathFor(ws),
        };
        state.McpServers.Add(new McpServer(
            "context7",
            "remote",
            Array.Empty<string>(),
            Array.Empty<KeyValuePair<string, string>>(),
            "https://mcp.context7.com/mcp",
            [new("Authorization", "Bearer ${CONTEXT7_TOKEN}")],
            true,
            ExtensionsCatalog.ConfigFileName));
        state.McpServers.Add(new McpServer(
            "filesystem",
            "local",
            ["npx", "-y", "@modelcontextprotocol/server-filesystem", "."],
            Array.Empty<KeyValuePair<string, string>>(),
            string.Empty,
            Array.Empty<KeyValuePair<string, string>>(),
            false,
            ExtensionsCatalog.ConfigFileName));

        state.Skills.Add(new ExtensionSkill(
            "code-review",
            "审查当前改动，指出风险与可执行的修复建议",
            ".opencode/skills/code-review/SKILL.md",
            "workspace",
            "# Code Review\n\n1. 先阅读 `git diff` 与相关测试。\n2. 标注性能、并发与边界条件风险。\n3. 给出最小可执行的修复建议，并补充回归测试。"));
        state.Skills.Add(new ExtensionSkill(
            "release-notes",
            "根据 Git 提交与改动生成结构化发布说明",
            ".opencode/commands/release-notes.md",
            "workspace",
            "# Release Notes\n\n按 **新增功能 / 修复 / 内部改进** 分组整理提交记录，\n每条说明写清用户影响与升级注意事项。\n\n> 提示：不要让发布说明只罗列 commit hash。"));

        state.Plugins.Add(new ExtensionPlugin("opencode-gitlab", ExtensionsCatalog.ConfigFileName, true));
        state.Plugins.Add(new ExtensionPlugin("opencode-notify", ExtensionsCatalog.ConfigFileName, true));
        state.Plugins.Add(new ExtensionPlugin("opencode-legacy", ExtensionsCatalog.ConfigFileName, false));
        return state;
    }

    ExtensionsSnapshot SnapshotOf(DemoExtensionsState state, string error = "") =>
        new(
            state.ConfigPath,
            true,
            state.McpServers.Select(CloneMcp).ToList(),
            state.Skills.ToList(),
            state.Plugins.Select(p => p with { }).ToList(),
            error);

    static McpServer CloneMcp(McpServer s) =>
        s with
        {
            Command = s.Command.ToList(),
            Environment = s.Environment.ToList(),
            Headers = s.Headers.ToList(),
        };

    public Task<ExtensionsSnapshot> LoadExtensionsAsync(string workspace, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_extLock)
        {
            var state = GetOrCreateExtState(workspace, DefaultWorkspace);
            return Task.FromResult(SnapshotOf(state));
        }
    }

    public Task<ExtensionsMutationResult> SaveExtensionsAsync(string workspace, ExtensionsConfigMutation mutation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_extLock)
        {
            var state = GetOrCreateExtState(workspace, DefaultWorkspace);
            string error = ApplyDemoMutation(state, mutation, out string message);
            var snapshot = SnapshotOf(state, error);
            return Task.FromResult(error.Length == 0
                ? new ExtensionsMutationResult(true, snapshot, string.Empty, message)
                : new ExtensionsMutationResult(false, snapshot, error, string.Empty));
        }
    }

    static string ApplyDemoMutation(DemoExtensionsState state, ExtensionsConfigMutation mutation, out string message)
    {
        message = string.Empty;
        if (mutation is null) return "未知的配置变更";
        switch (mutation.Kind)
        {
            case ExtensionsMutationKind.AddMcp:
            {
                string validation = ExtensionsCatalog.ValidateDraft(mutation.Draft);
                if (validation.Length > 0) return validation;
                var draft = mutation.Draft!;
                string name = draft.Name.Trim();
                string transport = draft.Transport.Trim().ToLowerInvariant();
                int index = state.McpServers.FindIndex(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                if (index < 0 && state.McpServers.Count >= ExtensionsCatalog.MaxMcpServers)
                    return "MCP 服务器数量已达上限（" + ExtensionsCatalog.MaxMcpServers + " 个）";
                var server = new McpServer(
                    name,
                    transport,
                    transport == "local" ? draft.Command.ToList() : new List<string>(),
                    transport == "local" && draft.Environment is not null ? draft.Environment.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value ?? string.Empty)).ToList() : new List<KeyValuePair<string, string>>(),
                    transport == "remote" ? draft.Url.Trim() : string.Empty,
                    transport == "remote" && draft.Headers is not null ? draft.Headers.Select(kv => new KeyValuePair<string, string>(kv.Key, kv.Value ?? string.Empty)).ToList() : new List<KeyValuePair<string, string>>(),
                    draft.Enabled,
                    ExtensionsCatalog.ConfigFileName);
                if (index >= 0) state.McpServers[index] = server;
                else state.McpServers.Add(server);
                message = "已保存 MCP 服务器：" + name;
                return string.Empty;
            }
            case ExtensionsMutationKind.ToggleMcp:
            {
                string name = (mutation.Name ?? string.Empty).Trim();
                int index = state.McpServers.FindIndex(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                if (index < 0) return "未找到 MCP 服务器：" + name;
                state.McpServers[index] = state.McpServers[index] with { Enabled = mutation.Enabled };
                message = (mutation.Enabled ? "已启用" : "已禁用") + " MCP：" + name;
                return string.Empty;
            }
            case ExtensionsMutationKind.RemoveMcp:
            {
                string name = (mutation.Name ?? string.Empty).Trim();
                int index = state.McpServers.FindIndex(s => string.Equals(s.Name, name, StringComparison.Ordinal));
                if (index < 0) return "未找到 MCP 服务器：" + name;
                state.McpServers.RemoveAt(index);
                message = "已移除 MCP：" + name;
                return string.Empty;
            }
            case ExtensionsMutationKind.AddPlugin:
            {
                string validation = ExtensionsCatalog.ValidatePluginName(mutation.Name);
                if (validation.Length > 0) return validation;
                string name = mutation.Name.Trim();
                int index = state.Plugins.FindIndex(p => string.Equals(p.Name, name, StringComparison.Ordinal));
                if (index < 0 && state.Plugins.Count >= ExtensionsCatalog.MaxPlugins)
                    return "插件数量已达上限（" + ExtensionsCatalog.MaxPlugins + " 个）";
                if (index >= 0) state.Plugins[index] = state.Plugins[index] with { Enabled = true, Source = ExtensionsCatalog.ConfigFileName };
                else state.Plugins.Add(new ExtensionPlugin(name, ExtensionsCatalog.ConfigFileName, true));
                message = "已添加插件：" + name;
                return string.Empty;
            }
            case ExtensionsMutationKind.TogglePlugin:
            {
                string name = (mutation.Name ?? string.Empty).Trim();
                int index = state.Plugins.FindIndex(p => string.Equals(p.Name, name, StringComparison.Ordinal));
                if (index < 0) return "未找到插件：" + name;
                state.Plugins[index] = state.Plugins[index] with { Enabled = mutation.Enabled };
                message = (mutation.Enabled ? "已启用" : "已禁用") + " 插件：" + name;
                return string.Empty;
            }
            case ExtensionsMutationKind.RemovePlugin:
            {
                string name = (mutation.Name ?? string.Empty).Trim();
                int index = state.Plugins.FindIndex(p => string.Equals(p.Name, name, StringComparison.Ordinal));
                if (index < 0) return "未找到插件：" + name;
                state.Plugins.RemoveAt(index);
                message = "已移除插件：" + name;
                return string.Empty;
            }
            default:
                return "未知的配置变更";
        }
    }
}
