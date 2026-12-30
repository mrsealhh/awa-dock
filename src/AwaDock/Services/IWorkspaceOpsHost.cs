using System.Threading;
using System.Threading.Tasks;

namespace AwaDock.Services;

/// <summary>工作区文件重命名 / 删除操作结果：成功时携带规范化后的新路径（删除时为被删除路径）。</summary>
public sealed record WorkspaceFileOpResult(
    bool Ok,
    string RelativePath,
    string OldRelativePath,
    string Error);

/// <summary>带内容版本校验的保存结果状态。</summary>
public enum WorkspaceWriteStatus
{
    Ok,
    Conflict,
    Error,
}

/// <summary>
/// 带版本校验的工作区保存结果：发生 <see cref="WorkspaceWriteStatus.Conflict"/> 时，
/// 携带磁盘上的最新文本、版本号与文件是否仍存在，供界面提示重新加载 / 覆盖保存 / 继续编辑。
/// </summary>
public sealed record WorkspaceCheckedWriteResult(
    WorkspaceWriteStatus Status,
    string RelativePath,
    long SizeBytes,
    string ContentVersion,
    string Error,
    string DiskContent,
    string DiskContentVersion,
    bool DiskExists)
{
    public bool Ok => Status == WorkspaceWriteStatus.Ok;
    public bool Conflict => Status == WorkspaceWriteStatus.Conflict;

    public static WorkspaceCheckedWriteResult Success(string relativePath, long sizeBytes, string contentVersion) =>
        new(WorkspaceWriteStatus.Ok, relativePath, sizeBytes, contentVersion, string.Empty, string.Empty, string.Empty, true);

    public static WorkspaceCheckedWriteResult ConflictResult(
        string relativePath,
        string diskContent,
        string diskContentVersion,
        bool diskExists,
        string message) =>
        new(WorkspaceWriteStatus.Conflict, relativePath, diskContent.Length, string.Empty, message, diskContent, diskContentVersion, diskExists);

    public static WorkspaceCheckedWriteResult Failure(string relativePath, string error) =>
        new(WorkspaceWriteStatus.Error, relativePath, 0, string.Empty, error, string.Empty, string.Empty, false);
}

/// <summary>
/// 可选宿主能力：工作区文件的新建 / 重命名 / 删除，以及带版本校验的保存（过期写入冲突保护）。
/// 不加入 <see cref="IHostServices"/> 以保持既有测试 Fake 宿主兼容；桌面端与演示宿主实现该接口。
/// </summary>
public interface IWorkspaceOpsHost
{
    /// <summary>在工作区内新建空文本文件；目标已存在时返回失败（拒绝覆盖）。</summary>
    Task<WorkspaceFileWriteResult> CreateWorkspaceFileAsync(string workspace, string relativePath, string content, CancellationToken ct);

    /// <summary>重命名工作区文件；目标路径已存在时拒绝覆盖，不允许移动目录或越界路径。</summary>
    Task<WorkspaceFileOpResult> RenameWorkspaceFileAsync(string workspace, string oldPath, string newPath, CancellationToken ct);

    /// <summary>删除工作区内的单个文件；拒绝目录、越界路径与被忽略目录。</summary>
    Task<WorkspaceFileOpResult> DeleteWorkspaceFileAsync(string workspace, string relativePath, CancellationToken ct);

    /// <summary>
    /// 校验磁盘当前内容版本后再写入：<paramref name="force"/> 为 false 且磁盘内容与
    /// <paramref name="expectedVersion"/> 不一致（或磁盘文件被删除 / 新出现）时返回 Conflict，
    /// 不修改磁盘内容；<paramref name="force"/> 为 true 时忽略版本强制覆盖。
    /// </summary>
    Task<WorkspaceCheckedWriteResult> WriteWorkspaceFileWithVersionAsync(
        string workspace,
        string relativePath,
        string content,
        string expectedVersion,
        bool force,
        CancellationToken ct);
}

/// <summary>
/// 可选宿主能力：工作区文件夹的新建 / 重命名（移动）/ 递归删除，以及把文件移动到目录。
/// 与 <see cref="IWorkspaceOpsHost"/> 分开定义，不加入 <see cref="IHostServices"/>，保持既有测试 Fake 宿主兼容；
/// 未实现该接口的宿主在界面上回退提示不支持。桌面端与演示宿主实现该接口。
/// </summary>
public interface IWorkspaceFolderOpsHost
{
    /// <summary>在工作区内新建目录（含必要父目录）；目标已存在（文件或目录）时返回失败。</summary>
    Task<WorkspaceFileOpResult> CreateWorkspaceFolderAsync(string workspace, string relativePath, CancellationToken ct);

    /// <summary>重命名 / 移动工作区目录；拒绝移动到自身子目录、已存在目标、越界、忽略目录与符号链接 / 重解析点。</summary>
    Task<WorkspaceFileOpResult> RenameWorkspaceFolderAsync(string workspace, string oldPath, string newPath, CancellationToken ct);

    /// <summary>递归删除工作区内的目录及其内容；拒绝符号链接 / 重解析点逃逸、忽略目录与越界路径。</summary>
    Task<WorkspaceFileOpResult> DeleteWorkspaceFolderAsync(string workspace, string relativePath, CancellationToken ct);

    /// <summary>把工作区文件移动到目标目录（targetFolder 为空表示工作区根目录）；拒绝覆盖已存在目标。</summary>
    Task<WorkspaceFileOpResult> MoveWorkspaceFileAsync(string workspace, string relativePath, string targetFolder, CancellationToken ct);

    /// <summary>
    /// 把工作区文件夹移动到目标目录（targetFolder 为空表示工作区根目录）；
    /// 拒绝移动到自身或自身后代、覆盖已存在目标、忽略目录、越界与符号链接 / 重解析点。
    /// 提供默认实现以兼容未实现该能力的旧宿主。
    /// </summary>
    Task<WorkspaceFileOpResult> MoveWorkspaceFolderAsync(string workspace, string relativePath, string targetFolder, CancellationToken ct) =>
        Task.FromResult(new WorkspaceFileOpResult(false, string.Empty, string.Empty, "当前宿主不支持移动文件夹"));
}
