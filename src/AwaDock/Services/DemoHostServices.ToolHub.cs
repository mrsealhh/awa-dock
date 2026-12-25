using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>
/// 演示 / 浏览器宿主的工具索引工作区接入：按工作区在内存中保存接入文件，不触碰本机文件系统。
/// 工作区名称包含 fail 时模拟写入失败；包含 removefail 时模拟移除失败，便于验证错误提示与可重试性。
/// </summary>
public sealed partial class DemoHostServices : IToolHubHost
{
    readonly object _demoToolHubLock = new();
    readonly Dictionary<string, Dictionary<string, string>> _demoToolHubFiles = new(StringComparer.OrdinalIgnoreCase);

    static string DemoToolHubKey(string workspace) =>
        workspace.Trim().Replace('\\', '/').TrimEnd('/');

    string DemoToolHubWorkspace(string? workspace) =>
        string.IsNullOrWhiteSpace(workspace) ? DefaultWorkspace : workspace!;

    public Task<ToolHubApplyResult> GetToolHubStatusAsync(string workspace, ToolHubApplyPlan? expected, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            string ws = DemoToolHubWorkspace(workspace);
            if (expected is not null && expected.Ok)
            {
                string planError = ToolHubApply.ValidatePlan(expected);
                if (planError.Length > 0) return Task.FromResult(DemoToolHubFail("工作区接入计划无效：" + planError));
            }
            lock (_demoToolHubLock)
            {
                var files = BuildDemoToolHubFiles(ws);
                var status = ToolHubApply.CompareStatus(files, expected);
                string appliedAt = string.Empty;
                if (status != ToolHubApplyStatus.NotApplied && _demoToolHubFiles.TryGetValue(DemoToolHubKey(ws), out var map) &&
                    map.TryGetValue(ToolHubApply.ManifestRelativePath, out string? manifest))
                {
                    appliedAt = ToolHubApply.ExtractManifestGeneratedAt(manifest);
                }
                return Task.FromResult(new ToolHubApplyResult(true, status, appliedAt, files, string.Empty, string.Empty));
            }
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult(DemoToolHubFail("已取消读取工作区接入状态"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(DemoToolHubFail("读取工作区接入状态失败：" + ex.Message));
        }
    }

    public Task<ToolHubApplyResult> ApplyToolHubAsync(string workspace, ToolHubApplyPlan plan, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            string planError = ToolHubApply.ValidatePlan(plan);
            if (planError.Length > 0) return Task.FromResult(DemoToolHubFail("工作区接入计划无效：" + planError));
            string ws = DemoToolHubWorkspace(workspace);
            if (ws.Contains("fail", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(DemoToolHubFail("演示故障：模拟写入工作区接入失败（工作区名称包含 fail）"));
            lock (_demoToolHubLock)
            {
                string key = DemoToolHubKey(ws);
                var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var files = new List<ToolHubAppliedFile>(plan.Files.Count);
                for (int i = 0; i < plan.Files.Count; i++)
                {
                    var file = plan.Files[i];
                    string content = file.Content ?? string.Empty;
                    map[file.RelativePath] = content;
                    long size = Encoding.UTF8.GetByteCount(content);
                    files.Add(new ToolHubAppliedFile(file.RelativePath, true, size, ToolHubApply.HashContent(file.RelativePath, content)));
                }
                _demoToolHubFiles[key] = map;
                string appliedAt = string.Empty;
                if (map.TryGetValue(ToolHubApply.ManifestRelativePath, out string? manifest))
                    appliedAt = ToolHubApply.ExtractManifestGeneratedAt(manifest);
                if (appliedAt.Length == 0) appliedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                return Task.FromResult(new ToolHubApplyResult(true, ToolHubApplyStatus.Applied, appliedAt, files, string.Empty, string.Empty));
            }
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult(DemoToolHubFail("已取消写入工作区接入"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(DemoToolHubFail("写入工作区接入失败：" + ex.Message));
        }
    }

    public Task<ToolHubApplyResult> RemoveToolHubAsync(string workspace, CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            string ws = DemoToolHubWorkspace(workspace);
            if (ws.Contains("removefail", StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(DemoToolHubFail("演示故障：模拟移除工作区接入失败（工作区名称包含 removefail）"));
            lock (_demoToolHubLock)
            {
                string key = DemoToolHubKey(ws);
                bool removed = _demoToolHubFiles.TryGetValue(key, out var map) && map.Count > 0;
                if (removed) _demoToolHubFiles.Remove(key);
                string message = removed
                    ? "已移除工作区接入（" + (map?.Count ?? 0).ToString(CultureInfo.InvariantCulture) + " 个文件）"
                    : "没有需要移除的工作区接入文件";
                return Task.FromResult(new ToolHubApplyResult(
                    true, ToolHubApplyStatus.NotApplied, string.Empty, Array.Empty<ToolHubAppliedFile>(), string.Empty, message));
            }
        }
        catch (OperationCanceledException)
        {
            return Task.FromResult(DemoToolHubFail("已取消移除工作区接入"));
        }
        catch (Exception ex)
        {
            return Task.FromResult(DemoToolHubFail("移除工作区接入失败：" + ex.Message));
        }
    }

    IReadOnlyList<ToolHubAppliedFile> BuildDemoToolHubFiles(string workspace)
    {
        var files = new List<ToolHubAppliedFile>(ToolHubApply.OwnedPaths.Count);
        _demoToolHubFiles.TryGetValue(DemoToolHubKey(workspace), out var map);
        for (int i = 0; i < ToolHubApply.OwnedPaths.Count; i++)
        {
            string rel = ToolHubApply.OwnedPaths[i];
            if (map is null || !map.TryGetValue(rel, out string? content))
            {
                files.Add(new ToolHubAppliedFile(rel, false, 0, string.Empty));
                continue;
            }
            long size = Encoding.UTF8.GetByteCount(content);
            files.Add(new ToolHubAppliedFile(rel, true, size, ToolHubApply.HashContent(rel, content)));
        }
        return files;
    }

    static ToolHubApplyResult DemoToolHubFail(string error) =>
        new(false, ToolHubApplyStatus.Error, string.Empty, Array.Empty<ToolHubAppliedFile>(),
            string.IsNullOrWhiteSpace(error) ? "工作区接入操作失败" : error, string.Empty);

    /// <summary>测试用：读取演示宿主内存中的接入文件快照（路径 → 内容）。</summary>
    public IReadOnlyDictionary<string, string> DemoToolHubSnapshot(string? workspace)
    {
        string ws = DemoToolHubWorkspace(workspace);
        lock (_demoToolHubLock)
        {
            if (!_demoToolHubFiles.TryGetValue(DemoToolHubKey(ws), out var map) || map.Count == 0)
                return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return new Dictionary<string, string>(map, StringComparer.OrdinalIgnoreCase);
        }
    }
}
