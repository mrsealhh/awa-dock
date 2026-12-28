using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>能力包下载 / 安装进度（Phase 为「准备中 / 下载中 / 校验中 / 写入中 / 卸载中」）。</summary>
public sealed record CapabilityDownloadProgress(
    string PackId,
    string Phase,
    string File,
    int Percent,
    long BytesReceived,
    long TotalBytes);

/// <summary>加载能力目录的结果；失败时 Error 为可直接展示的中文说明。</summary>
public sealed record CapabilityCatalogResult(
    bool Ok,
    CapabilityCatalog? Catalog,
    string Error,
    string SourceUrl,
    bool BuiltIn,
    CatalogTrustResult? Trust = null);

/// <summary>安装 / 更新能力包的结果，始终带回卸载前后的已安装列表供状态同步。</summary>
public sealed record CapabilityInstallResult(
    bool Ok,
    InstalledCapability? Installed,
    IReadOnlyList<InstalledCapability> InstalledList,
    string Error,
    string Message);

/// <summary>卸载能力包的结果。</summary>
public sealed record CapabilityUninstallResult(
    bool Ok,
    IReadOnlyList<InstalledCapability> InstalledList,
    string Error,
    string Message);

/// <summary>
/// 可选宿主能力：能力库（从目录按需下载并安装 MCP / Skill / Plugin 能力包）。
/// 宿主实现不得向 UI 抛出裸异常，错误统一通过结果对象的 Error 返回。
/// </summary>
public interface ICapabilityLibraryHost
{
    /// <summary>
    /// 加载能力目录：catalogUrl 为空时返回内置离线目录；非空时必须为 HTTPS 地址（超时 8 秒、1 MB 大小上限）。
    /// </summary>
    Task<CapabilityCatalogResult> LoadCatalogAsync(string? catalogUrl, CancellationToken ct);

    /// <summary>
    /// 下载并安装（或更新）能力包：校验大小与 SHA-256，原子写入工作区文件并安全更新 opencode.json 与安装清单；
    /// 任一步失败都会回滚已写入的内容。
    /// </summary>
    Task<CapabilityInstallResult> InstallPackAsync(
        string workspace,
        CapabilityPack pack,
        string? catalogBaseUrl,
        IProgress<CapabilityDownloadProgress>? progress,
        CancellationToken ct);

    /// <summary>按已安装清单卸载能力包：只移除清单记录过的文件与匹配的配置条目。</summary>
    Task<CapabilityUninstallResult> UninstallPackAsync(string workspace, string packId, CancellationToken ct);

    /// <summary>读取当前工作区已安装的能力清单（无清单返回空列表）。</summary>
    Task<IReadOnlyList<InstalledCapability>> ListInstalledAsync(string workspace, CancellationToken ct);
}
