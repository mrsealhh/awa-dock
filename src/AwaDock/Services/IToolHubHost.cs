using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>
/// 可选宿主能力：把工具索引（Tool Hub）接入当前工作区，写入由本功能拥有的清单 / 技能 / 搜索定义文件。
/// 宿主实现不得向 UI 抛出裸异常，错误统一通过 <see cref="ToolHubApplyResult.Error"/> 返回。
/// </summary>
public interface IToolHubHost
{
    /// <summary>
    /// 读取当前工作区的接入状态：按期望计划（可为空）比较现有文件哈希，返回 NotApplied / Applied / Outdated / Error。
    /// </summary>
    Task<ToolHubApplyResult> GetToolHubStatusAsync(string workspace, ToolHubApplyPlan? expected, CancellationToken ct);

    /// <summary>
    /// 原子写入或更新接入文件（只允许 plan 中的受管路径）；任一步失败时回滚本次已写入内容。
    /// </summary>
    Task<ToolHubApplyResult> ApplyToolHubAsync(string workspace, ToolHubApplyPlan plan, CancellationToken ct);

    /// <summary>
    /// 移除由本功能写入的接入文件（校验内容所有权，清理空目录，不触碰无关文件）。
    /// </summary>
    Task<ToolHubApplyResult> RemoveToolHubAsync(string workspace, CancellationToken ct);
}
