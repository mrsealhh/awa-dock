using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>
/// 可选宿主能力：时间旅行快照（工作区文件 + 对话边界）、差异预览、备份后恢复。
/// 桌面端持久化到本机，演示 / 浏览器宿主为内存快照；未实现的宿主不会暴露给 UI。
/// </summary>
public interface ITimeTravelHost
{
    /// <summary>宿主能力提示（演示 / 只读环境说明）；桌面端为空字符串。</summary>
    string TimeTravelNote { get; }

    /// <summary>采集当前工作区快照并登记到会话；失败或取消返回 null。</summary>
    Task<TimeTravelSnapshotMeta?> CaptureTimeTravelSnapshotAsync(
        string workspace,
        string sessionId,
        int turnNumber,
        string label,
        string title,
        int itemCount,
        CancellationToken ct);

    /// <summary>列出工作区 + 会话下的快照元信息（最新在前）。</summary>
    Task<IReadOnlyList<TimeTravelSnapshotMeta>> ListTimeTravelSnapshotsAsync(string workspace, string sessionId, CancellationToken ct);

    /// <summary>计算指定快照与当前工作区的差异预览；找不到 / 属于其他工作区返回 null。</summary>
    Task<TimeTravelPreview?> PreviewTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct);

    /// <summary>恢复指定快照的代码状态；必须先备份受影响文件，失败不修改任何文件。</summary>
    Task<TimeTravelRestoreResult> RestoreTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct);

    /// <summary>删除指定快照；成功返回 true。</summary>
    Task<bool> DeleteTimeTravelSnapshotAsync(string workspace, string sessionId, string snapshotId, CancellationToken ct);
}
