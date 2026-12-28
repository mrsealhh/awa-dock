using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>
/// 演示 / 浏览器宿主的能力库实现：使用内存中的示例目录与安装清单，不访问网络也不写本机文件；
/// 安装 / 卸载会同步修改 DemoHostServices 的扩展快照（MCP / Skills / Plugins），便于端到端演示。
/// </summary>
public sealed partial class DemoHostServices : ICapabilityLibraryHost
{
    readonly Dictionary<string, List<InstalledCapability>> _demoLibraryInstalled = new(StringComparer.OrdinalIgnoreCase);

    static string LibraryKey(string? workspace, string defaultWorkspace) =>
        ExtWorkspaceKey(string.IsNullOrWhiteSpace(workspace) ? defaultWorkspace : workspace!);

    static List<InstalledCapability> CloneInstalled(IReadOnlyList<InstalledCapability>? list)
    {
        if (list is null || list.Count == 0) return new List<InstalledCapability>();
        var copy = new List<InstalledCapability>(list.Count);
        foreach (var item in list)
        {
            copy.Add(item with { Files = item.Files is null ? Array.Empty<string>() : item.Files.ToList() });
        }
        return copy;
    }

    public Task<CapabilityCatalogResult> LoadCatalogAsync(string? catalogUrl, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string url = (catalogUrl ?? string.Empty).Trim();
        if (url.Length == 0)
        {
            lock (_trustGate)
            {
                var store = GetDemoTrustStoreLocked();
                var verified = CatalogTrust.VerifyCatalogSignature(CatalogTrust.DemoSignedCatalogJson, store.Keys);
                return Task.FromResult(new CapabilityCatalogResult(true, CapabilityLibrary.DemoCatalog, string.Empty, string.Empty, true, verified));
            }
        }
        string validation = CapabilityLibrary.ValidateCatalogUrl(url);
        if (validation.Length > 0)
            return Task.FromResult(new CapabilityCatalogResult(false, null, validation, url, false));
        return Task.FromResult(new CapabilityCatalogResult(
            false,
            null,
            "演示宿主不访问网络，无法加载自定义能力目录；清空地址即可使用内置示例目录",
            url,
            false));
    }

    public Task<CapabilityInstallResult> InstallPackAsync(
        string workspace,
        CapabilityPack pack,
        string? catalogBaseUrl,
        IProgress<CapabilityDownloadProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            if (!CapabilityLibrary.TryPlanInstall(pack, catalogBaseUrl, out var plan, out string planError) || plan is null)
                return Task.FromResult(DemoInstallFail(planError));

            // 人为故障包：用于验证错误提示、回滚与界面保持可用
            if (plan.PackId.Contains("broken", StringComparison.OrdinalIgnoreCase) ||
                plan.PackId.Contains("fail", StringComparison.OrdinalIgnoreCase))
            {
                progress?.Report(new CapabilityDownloadProgress(plan.PackId, "下载中", plan.Files.FirstOrDefault()?.RelativePath ?? string.Empty, 30, 3, 10));
                return Task.FromResult(DemoInstallFail("演示故障：能力包 " + plan.PackId + " 安装失败（用于验证错误提示与回滚）"));
            }
            if (plan.Files.Any(f => f.IsDownload))
                return Task.FromResult(DemoInstallFail("演示宿主不下载网络文件；请使用内嵌内容或配置型能力包"));

            progress?.Report(new CapabilityDownloadProgress(plan.PackId, "准备中", string.Empty, 0, 0, plan.TotalBytes));
            progress?.Report(new CapabilityDownloadProgress(plan.PackId, "校验中", string.Empty, 50, plan.TotalBytes, plan.TotalBytes));
            ct.ThrowIfCancellationRequested();

            lock (_extLock)
            {
                var state = GetOrCreateExtState(workspace, DefaultWorkspace);
                string key = LibraryKey(workspace, DefaultWorkspace);
                if (!_demoLibraryInstalled.TryGetValue(key, out var installedList))
                {
                    installedList = new List<InstalledCapability>();
                    _demoLibraryInstalled[key] = installedList;
                }
                var existing = CapabilityLibrary.FindInstalled(installedList, plan.PackId);

                if (plan.Mcp is not null)
                {
                    string mcpError = ApplyDemoMutation(
                        state,
                        new ExtensionsConfigMutation(ExtensionsMutationKind.AddMcp, plan.Mcp.Name, plan.Mcp.Enabled, plan.Mcp.ToDraft()),
                        out _);
                    if (mcpError.Length > 0) return Task.FromResult(DemoInstallFail("写入 MCP 配置失败：" + mcpError));
                }
                if (plan.PluginName.Length > 0)
                {
                    string pluginError = ApplyDemoMutation(
                        state,
                        new ExtensionsConfigMutation(ExtensionsMutationKind.AddPlugin, plan.PluginName),
                        out _);
                    if (pluginError.Length > 0) return Task.FromResult(DemoInstallFail("写入插件配置失败：" + pluginError));
                }

                var newPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var file in plan.Files)
                {
                    newPaths.Add(file.RelativePath);
                    if (file.Content is null) continue;
                    var skill = ExtensionsCatalog.ParseSkillMarkdown(file.RelativePath, file.Content, "workspace");
                    int index = state.Skills.FindIndex(s => string.Equals(s.Path, file.RelativePath, StringComparison.OrdinalIgnoreCase));
                    if (index >= 0) state.Skills[index] = skill;
                    else state.Skills.Add(skill);
                }
                if (existing?.Files is not null)
                {
                    foreach (string oldPath in existing.Files)
                    {
                        if (newPaths.Contains(oldPath)) continue;
                        state.Skills.RemoveAll(s => string.Equals(s.Path, oldPath, StringComparison.OrdinalIgnoreCase));
                    }
                }

                progress?.Report(new CapabilityDownloadProgress(plan.PackId, "写入中", string.Empty, 100, plan.TotalBytes, plan.TotalBytes));
                var entry = new InstalledCapability(
                    plan.PackId,
                    plan.Version,
                    plan.PackName,
                    plan.Kind,
                    DateTimeOffset.UtcNow.ToString("O"),
                    plan.Files.Select(f => f.RelativePath).ToArray(),
                    plan.Mcp?.Name ?? string.Empty,
                    plan.PluginName,
                    plan.Mcp);
                int existingIndex = installedList.FindIndex(i => string.Equals(i.Id, plan.PackId, StringComparison.OrdinalIgnoreCase));
                if (existingIndex >= 0) installedList[existingIndex] = entry;
                else installedList.Add(entry);
                var snapshot = CloneInstalled(installedList);
                string message = (existing is null ? "已安装能力：" : "已更新能力：") + plan.PackName + " v" + plan.Version;
                return Task.FromResult(new CapabilityInstallResult(true, entry, snapshot, string.Empty, message));
            }
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult(DemoInstallFail("已取消安装能力包"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(DemoInstallFail("安装能力包失败：" + ex.Message));
        }
    }

    public Task<CapabilityUninstallResult> UninstallPackAsync(string workspace, string packId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            string id = (packId ?? string.Empty).Trim();
            if (id.Length == 0) return Task.FromResult(DemoUninstallFail("能力包 ID 不能为空"));
            lock (_extLock)
            {
                string key = LibraryKey(workspace, DefaultWorkspace);
                if (!_demoLibraryInstalled.TryGetValue(key, out var installedList) ||
                    CapabilityLibrary.FindInstalled(installedList, id) is not { } entry)
                    return Task.FromResult(DemoUninstallFail("未安装能力：" + id));
                if (!CapabilityLibrary.TryPlanUninstall(entry, out var plan, out string planError) || plan is null)
                    return Task.FromResult(DemoUninstallFail(planError));

                var state = GetOrCreateExtState(workspace, DefaultWorkspace);
                if (plan.Mcp is not null && plan.McpName.Length > 0)
                {
                    var current = state.McpServers.FirstOrDefault(s => string.Equals(s.Name, plan.McpName, StringComparison.Ordinal));
                    if (current is not null && CapabilityLibrary.McpMatches(current, plan.Mcp))
                        ApplyDemoMutation(state, new ExtensionsConfigMutation(ExtensionsMutationKind.RemoveMcp, plan.McpName), out _);
                }
                if (plan.PluginName.Length > 0)
                {
                    bool present = state.Plugins.Any(p => string.Equals(p.Name, plan.PluginName, StringComparison.Ordinal));
                    if (present)
                        ApplyDemoMutation(state, new ExtensionsConfigMutation(ExtensionsMutationKind.RemovePlugin, plan.PluginName), out _);
                }
                var fileSet = new HashSet<string>(plan.Files, StringComparer.OrdinalIgnoreCase);
                state.Skills.RemoveAll(s => fileSet.Contains(s.Path));
                installedList.RemoveAll(i => string.Equals(i.Id, entry.Id, StringComparison.OrdinalIgnoreCase));
                var snapshot = CloneInstalled(installedList);
                string message = "已卸载能力：" + (string.IsNullOrWhiteSpace(entry.Name) ? entry.Id : entry.Name);
                return Task.FromResult(new CapabilityUninstallResult(true, snapshot, string.Empty, message));
            }
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult(DemoUninstallFail("已取消卸载能力包"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(DemoUninstallFail("卸载能力包失败：" + ex.Message));
        }
    }

    public Task<IReadOnlyList<InstalledCapability>> ListInstalledAsync(string workspace, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_extLock)
        {
            string key = LibraryKey(workspace, DefaultWorkspace);
            if (!_demoLibraryInstalled.TryGetValue(key, out var installedList))
                return Task.FromResult<IReadOnlyList<InstalledCapability>>(Array.Empty<InstalledCapability>());
            return Task.FromResult<IReadOnlyList<InstalledCapability>>(CloneInstalled(installedList));
        }
    }

    static CapabilityInstallResult DemoInstallFail(string error) =>
        new(false, null, Array.Empty<InstalledCapability>(), string.IsNullOrWhiteSpace(error) ? "安装能力包失败" : error, string.Empty);

    static CapabilityUninstallResult DemoUninstallFail(string error) =>
        new(false, Array.Empty<InstalledCapability>(), string.IsNullOrWhiteSpace(error) ? "卸载能力包失败" : error, string.Empty);
}
