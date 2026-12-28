using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端能力库宿主：HTTPS 目录加载（8 秒超时、1 MB 上限、最多 3 次重定向）、
/// 流式下载并校验大小 / SHA-256、原子写入并在失败时回滚，全程不执行任何下载的脚本。
/// </summary>
public sealed partial class DesktopHostServices : ICapabilityLibraryHost
{
    const int LibraryTimeoutSeconds = 8;
    const int LibraryMaxRedirects = 3;

    static readonly HttpClient LibraryHttp = CreateLibraryHttpClient();
    static readonly UTF8Encoding LibraryUtf8NoBom = new(false);
    static readonly UTF8Encoding LibraryUtf8Strict = new(false, true);

    readonly SemaphoreSlim _libraryGate = new(1, 1);

    static HttpClient CreateLibraryHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(4),
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    // ---------------------------------------------------------------- load catalog

    public async Task<CapabilityCatalogResult> LoadCatalogAsync(string? catalogUrl, CancellationToken ct)
    {
        string url = (catalogUrl ?? string.Empty).Trim();
        if (url.Length == 0)
            return new CapabilityCatalogResult(true, CapabilityLibrary.BuiltInCatalog, string.Empty, string.Empty, true, CatalogTrustResult.BuiltinVerified());

        string validation = CapabilityLibrary.ValidateCatalogUrl(url);
        if (validation.Length > 0)
            return new CapabilityCatalogResult(false, null, validation, url, false);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(LibraryTimeoutSeconds));
        try
        {
            var (bytes, finalUrl, error) = await LibraryDownloadBytesAsync(
                LibraryHttp, url, CapabilityLibrary.MaxCatalogBytes, timeoutCts.Token, null).ConfigureAwait(false);
            if (bytes is null)
                return new CapabilityCatalogResult(false, null, "加载能力目录失败：" + error, finalUrl.Length > 0 ? finalUrl : url, false);
            if (!TryDecodeUtf8Text(bytes, out string? json, out string decodeError) || json is null)
                return new CapabilityCatalogResult(false, null, "能力目录解析失败：" + decodeError, finalUrl, false);
            var trustStore = ReadTrustStoreCore();
            var trust = CatalogTrust.VerifyCatalogSignature(json, trustStore.Keys);
            if (trust.Status is CatalogTrustStatus.InvalidSignature or CatalogTrustStatus.Malformed)
                return new CapabilityCatalogResult(false, null, "能力目录签名校验失败：" + trust.Summary, finalUrl, false, trust);
            if (!CapabilityLibrary.TryParseCatalog(json, finalUrl, out var catalog, out string parseError) || catalog is null)
                return new CapabilityCatalogResult(false, null, parseError, finalUrl, false, trust);
            return new CapabilityCatalogResult(true, catalog, string.Empty, finalUrl, false, trust);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return new CapabilityCatalogResult(false, null, "加载能力目录超时（8 秒），请检查网络后重试", url, false);
        }
        catch (OperationCanceledException)
        {
            return new CapabilityCatalogResult(false, null, "已取消加载能力目录", url, false);
        }
        catch (Exception ex)
        {
            return new CapabilityCatalogResult(false, null, "加载能力目录失败：" + ex.Message, url, false);
        }
    }

    // ---------------------------------------------------------------- install

    public async Task<CapabilityInstallResult> InstallPackAsync(
        string workspace,
        CapabilityPack pack,
        string? catalogBaseUrl,
        IProgress<CapabilityDownloadProgress>? progress,
        CancellationToken ct)
    {
        try
        {
            await _libraryGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return InstallFail("已取消安装能力包");
        }
        catch (Exception ex)
        {
            return InstallFail("安装能力包失败：" + ex.Message);
        }
        try
        {
            return await InstallPackCoreAsync(workspace, pack, catalogBaseUrl, progress, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return InstallFail("已取消安装能力包");
        }
        catch (Exception ex)
        {
            return InstallFail("安装能力包失败：" + ex.Message);
        }
        finally
        {
            _libraryGate.Release();
        }
    }

    async Task<CapabilityInstallResult> InstallPackCoreAsync(
        string workspace,
        CapabilityPack pack,
        string? catalogBaseUrl,
        IProgress<CapabilityDownloadProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string ws = (workspace ?? string.Empty).Trim();
        if (ws.Length == 0 || !Directory.Exists(ws)) return InstallFail("工作区目录不存在");
        string wsRoot;
        try
        {
            wsRoot = Path.GetFullPath(ws);
        }
        catch
        {
            return InstallFail("无效的工作区路径");
        }
        if (!CapabilityLibrary.TryPlanInstall(pack, catalogBaseUrl, out var plan, out string planError) || plan is null)
            return InstallFail(planError);
        progress?.Report(new CapabilityDownloadProgress(plan.PackId, "准备中", string.Empty, 0, 0, plan.TotalBytes));

        // 1. 读取安装清单
        if (!TryResolveWorkspaceFile(wsRoot, CapabilityLibrary.ManifestRelativePath, out string manifestFull, out string manifestPathError))
            return InstallFail(manifestPathError);
        if (FindReparsePoint(wsRoot, CapabilityLibrary.ManifestRelativePath, includeLeaf: true, out _))
            return InstallFail("安装清单路径包含符号链接或重解析点，已拒绝操作");
        var manifestRead = ReadFileLimited(manifestFull, CapabilityLibrary.MaxManifestBytes);
        if (manifestRead.Error.Length > 0)
            return InstallFail("读取已安装能力清单失败：" + manifestRead.Error);
        byte[]? manifestBackup = manifestRead.Exists ? manifestRead.Bytes : null;
        bool manifestExisted = manifestRead.Exists;
        string manifestText = string.Empty;
        if (manifestBackup is not null)
        {
            if (!TryDecodeUtf8Text(manifestBackup, out string? mt, out string mDecodeError) || mt is null)
                return InstallFail("已安装能力清单不是合法 UTF-8 文本：" + mDecodeError);
            manifestText = mt;
        }
        if (!CapabilityLibrary.TryParseManifest(manifestText, out var installedRaw, out string manifestError))
            return InstallFail("已安装能力清单损坏：" + manifestError + "；请先修复 " + CapabilityLibrary.ManifestRelativePath);
        var installed = installedRaw.ToList();
        var existing = CapabilityLibrary.FindInstalled(installed, plan.PackId);

        // 2. 文件冲突检查（不覆盖非本能力拥有的文件）
        foreach (var f in plan.Files)
        {
            if (!TryResolveWorkspaceFile(wsRoot, f.RelativePath, out string full, out string pathError))
                return InstallFail(pathError);
            if (FindReparsePoint(wsRoot, f.RelativePath, includeLeaf: true, out _))
                return InstallFail("目标文件路径包含符号链接或重解析点，已拒绝写入：" + f.RelativePath);
            bool ownedByExisting = existing?.Files is not null &&
                                   existing.Files.Contains(f.RelativePath, StringComparer.OrdinalIgnoreCase);
            foreach (var other in installed)
            {
                if (existing is not null && string.Equals(other.Id, existing.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (other.Files is not null && other.Files.Contains(f.RelativePath, StringComparer.OrdinalIgnoreCase))
                    return InstallFail("目标文件已属于其他已安装能力：" + f.RelativePath);
            }
            if (File.Exists(full) && !ownedByExisting)
                return InstallFail("目标文件已存在且不属于当前能力：" + f.RelativePath);
        }

        // 3. 配置检查与内存变更（只在不写任何文件前完成校验）
        bool needsConfig = plan.Mcp is not null || plan.PluginName.Length > 0;
        string configFull = Path.Combine(wsRoot, ExtensionsCatalog.ConfigFileName);
        byte[]? configBackup = null;
        bool configExisted = false;
        string? configJson = null;
        if (needsConfig)
        {
            if (FindReparsePoint(wsRoot, ExtensionsCatalog.ConfigFileName, includeLeaf: true, out _))
                return InstallFail("opencode.json 包含符号链接或重解析点，已拒绝写入");
            var cfgRead = ReadFileLimited(configFull, ExtensionsCatalog.MaxConfigBytes);
            if (cfgRead.Error.Length > 0)
                return InstallFail("读取 opencode.json 失败：" + cfgRead.Error);
            configExisted = cfgRead.Exists;
            configBackup = cfgRead.Bytes;
            OpenCodeConfigDocument doc;
            if (configExisted)
            {
                if (!TryDecodeUtf8Text(cfgRead.Bytes!, out string? cfgText, out string cfgDecodeError) || cfgText is null)
                    return InstallFail("读取 opencode.json 失败：" + cfgDecodeError);
                if (!OpenCodeConfigDocument.TryParse(cfgText, out var parsed, out string parseError) || parsed is null)
                    return InstallFail(parseError + "；为避免覆盖已有配置，请先修复文件内容");
                doc = parsed;
            }
            else
            {
                doc = OpenCodeConfigDocument.CreateNew();
            }

            if (plan.Mcp is not null)
            {
                var current = doc.ReadMcpServers().FirstOrDefault(s => string.Equals(s.Name, plan.Mcp.Name, StringComparison.Ordinal));
                bool ownedBySame = existing is not null && string.Equals(existing.McpName, plan.Mcp.Name, StringComparison.Ordinal);
                if (current is not null && !ownedBySame)
                    return InstallFail("MCP 名称已存在于 opencode.json，且不属于当前能力：" + plan.Mcp.Name);
                foreach (var other in installed)
                {
                    if (existing is not null && string.Equals(other.Id, existing.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(other.McpName, plan.Mcp.Name, StringComparison.Ordinal))
                        return InstallFail("MCP 名称已被其他已安装能力占用：" + plan.Mcp.Name);
                }
            }
            if (plan.PluginName.Length > 0)
            {
                bool currentHas = doc.ReadPlugins().Any(p => string.Equals(p.Name, plan.PluginName, StringComparison.Ordinal));
                bool ownedBySame = existing is not null && string.Equals(existing.PluginName, plan.PluginName, StringComparison.Ordinal);
                if (currentHas && !ownedBySame)
                    return InstallFail("插件已存在于 opencode.json，且不属于当前能力：" + plan.PluginName);
                foreach (var other in installed)
                {
                    if (existing is not null && string.Equals(other.Id, existing.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.Equals(other.PluginName, plan.PluginName, StringComparison.Ordinal))
                        return InstallFail("插件已被其他已安装能力占用：" + plan.PluginName);
                }
            }

            string applyError = CapabilityLibrary.ApplyInstallToConfig(doc, plan);
            if (applyError.Length > 0) return InstallFail(applyError);
            configJson = doc.ToJson();
            if (Encoding.UTF8.GetByteCount(configJson) > ExtensionsCatalog.MaxConfigBytes)
                return InstallFail("opencode.json 超过 " + WorkspaceFiles.FormatSize(ExtensionsCatalog.MaxConfigBytes) + " 大小上限，未写入");
        }

        // 4. 下载 / 校验所有产物（全部在内存完成，失败时不触碰磁盘）
        long totalDeclared = 0;
        foreach (var f in plan.Files)
            if (f.IsDownload) totalDeclared += Math.Max(0, f.SizeBytes);
        var artifacts = new List<(CapabilityPlannedFile File, byte[] Bytes)>(plan.Files.Count);
        long actualTotal = 0;
        foreach (var f in plan.Files)
        {
            ct.ThrowIfCancellationRequested();
            byte[] bytes;
            if (!f.IsDownload)
            {
                bytes = LibraryUtf8NoBom.GetBytes(f.Content ?? string.Empty);
            }
            else
            {
                progress?.Report(new CapabilityDownloadProgress(plan.PackId, "下载中", f.RelativePath, 0, 0, totalDeclared > 0 ? totalDeclared : f.SizeBytes));
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(LibraryTimeoutSeconds));
                (byte[]? Bytes, string FinalUrl, string Error) dl;
                long expected = f.SizeBytes;
                long lastReportedPct = -1;
                try
                {
                    dl = await LibraryDownloadBytesAsync(
                        LibraryHttp,
                        f.DownloadUrl,
                        CapabilityLibrary.MaxFileBytes,
                        timeoutCts.Token,
                        (received, headerTotal) =>
                        {
                            long total = headerTotal > 0 ? headerTotal : expected;
                            long pct = total > 0 ? Math.Clamp(received * 100 / total, 0, 100) : 0;
                            if (pct == lastReportedPct) return;
                            lastReportedPct = pct;
                            progress?.Report(new CapabilityDownloadProgress(
                                plan.PackId, "下载中", f.RelativePath, (int)pct, received, total));
                        }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    return InstallFail("下载文件超时（8 秒）：" + f.RelativePath);
                }
                if (dl.Bytes is null)
                    return InstallFail("下载 " + f.RelativePath + " 失败：" + dl.Error);
                bytes = dl.Bytes;
                progress?.Report(new CapabilityDownloadProgress(
                    plan.PackId, "校验中", f.RelativePath, 100, bytes.Length, bytes.Length));
            }
            if (bytes.Length == 0)
                return InstallFail("文件内容为空：" + f.RelativePath);
            if (bytes.Length > CapabilityLibrary.MaxFileBytes)
                return InstallFail("文件 " + f.RelativePath + " 超过 " + WorkspaceFiles.FormatSize(CapabilityLibrary.MaxFileBytes) + " 上限");
            string actualSha = UpdateLogic.ComputeSha256(bytes);
            if (!string.Equals(actualSha, f.Sha256, StringComparison.OrdinalIgnoreCase))
                return InstallFail("文件 " + f.RelativePath + " 的 SHA-256 校验失败，已中止安装");
            if (f.IsDownload)
            {
                if (!TryDecodeUtf8Text(bytes, out string? text, out string textError) || text is null)
                    return InstallFail("文件 " + f.RelativePath + " 不是合法 UTF-8 文本：" + textError);
                if (text.Length == 0)
                    return InstallFail("文件内容为空：" + f.RelativePath);
                bytes = LibraryUtf8NoBom.GetBytes(text);
            }
            actualTotal += bytes.Length;
            if (actualTotal > CapabilityLibrary.MaxPackBytes)
                return InstallFail("能力包实际大小超过单包 " + WorkspaceFiles.FormatSize(CapabilityLibrary.MaxPackBytes) + " 上限");
            artifacts.Add((f, bytes));
        }

        // 5. 计算新清单（先不落盘）
        string installedAt = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
        var entry = new InstalledCapability(
            plan.PackId,
            plan.Version,
            plan.PackName,
            plan.Kind,
            installedAt,
            artifacts.Select(a => a.File.RelativePath).ToArray(),
            plan.Mcp?.Name ?? string.Empty,
            plan.PluginName,
            plan.Mcp);
        var updatedInstalled = new List<InstalledCapability>(installed.Count + 1);
        bool replaced = false;
        foreach (var item in installed)
        {
            if (string.Equals(item.Id, plan.PackId, StringComparison.OrdinalIgnoreCase))
            {
                updatedInstalled.Add(entry);
                replaced = true;
            }
            else
            {
                updatedInstalled.Add(item);
            }
        }
        if (!replaced) updatedInstalled.Add(entry);
        string manifestJson = CapabilityLibrary.SerializeManifest(updatedInstalled);
        byte[] manifestBytes = LibraryUtf8NoBom.GetBytes(manifestJson);
        if (manifestBytes.Length > CapabilityLibrary.MaxManifestBytes)
            return InstallFail("已安装能力清单超过 " + WorkspaceFiles.FormatSize(CapabilityLibrary.MaxManifestBytes) + " 大小上限");

        // 6. 写入阶段：任何一步失败都回滚
        ct.ThrowIfCancellationRequested();
        progress?.Report(new CapabilityDownloadProgress(plan.PackId, "写入中", string.Empty, 100, actualTotal, actualTotal));
        var written = new List<(string Full, byte[]? Backup, bool Existed)>();
        var createdDirs = new List<string>();

        void Rollback()
        {
            for (int i = written.Count - 1; i >= 0; i--)
            {
                var (full, backup, existed) = written[i];
                try
                {
                    if (existed && backup is not null)
                    {
                        WriteBytesAtomicNoCancel(full, backup);
                    }
                    else if (File.Exists(full))
                    {
                        File.Delete(full);
                    }
                }
                catch
                {
                    // 回滚尽力而为
                }
            }
            for (int i = createdDirs.Count - 1; i >= 0; i--)
            {
                try
                {
                    string dir = createdDirs[i];
                    if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
                        Directory.Delete(dir);
                }
                catch
                {
                }
            }
        }

        try
        {
            // 6.1 写入能力包文件
            foreach (var (file, bytes) in artifacts)
            {
                ct.ThrowIfCancellationRequested();
                if (!TryResolveWorkspaceFile(wsRoot, file.RelativePath, out string full, out string pathError))
                    throw new IOException(pathError);
                if (FindReparsePoint(wsRoot, file.RelativePath, includeLeaf: true, out _))
                    throw new IOException("目标文件路径包含符号链接或重解析点：" + file.RelativePath);
                if (!EnsureDirectoryFor(wsRoot, file.RelativePath, createdDirs, out string dirError))
                    throw new IOException(dirError);
                bool existed = File.Exists(full);
                byte[]? backup = existed ? File.ReadAllBytes(full) : null;
                string? writeError = WriteBytesAtomic(full, bytes, ct);
                if (!string.IsNullOrEmpty(writeError)) throw new IOException(writeError);
                written.Add((full, backup, existed));
            }

            // 6.2 删除旧版本遗留文件（仅当前能力安装记录里的旧文件，且仅当不在新文件列表中）
            if (existing?.Files is not null)
            {
                var newSet = new HashSet<string>(artifacts.Select(a => a.File.RelativePath), StringComparer.OrdinalIgnoreCase);
                foreach (string oldRel in existing.Files)
                {
                    if (newSet.Contains(oldRel)) continue;
                    if (!CapabilityLibrary.TryNormalizeTargetPath(oldRel, out string normalizedOld, out _)) continue;
                    if (!TryResolveWorkspaceFile(wsRoot, normalizedOld, out string oldFull, out _)) continue;
                    if (FindReparsePoint(wsRoot, normalizedOld, includeLeaf: true, out _)) continue;
                    try
                    {
                        if (!File.Exists(oldFull)) continue;
                        byte[] oldBytes = File.ReadAllBytes(oldFull);
                        File.Delete(oldFull);
                        written.Add((oldFull, oldBytes, true));
                    }
                    catch
                    {
                        // 旧文件清理失败不影响新版本安装
                    }
                }
            }

            // 6.3 写入 opencode.json
            if (needsConfig && configJson is not null)
            {
                ct.ThrowIfCancellationRequested();
                if (FindReparsePoint(wsRoot, ExtensionsCatalog.ConfigFileName, includeLeaf: true, out _))
                    throw new IOException("opencode.json 包含符号链接或重解析点");
                string? cfgWriteError = WriteBytesAtomic(configFull, LibraryUtf8NoBom.GetBytes(configJson), ct);
                if (!string.IsNullOrEmpty(cfgWriteError)) throw new IOException(cfgWriteError);
                written.Add((configFull, configBackup, configExisted));
            }

            // 6.4 写入安装清单
            ct.ThrowIfCancellationRequested();
            if (!EnsureDirectoryFor(wsRoot, CapabilityLibrary.ManifestRelativePath, createdDirs, out string manifestDirError))
                throw new IOException(manifestDirError);
            string? manifestWriteError = WriteBytesAtomic(manifestFull, manifestBytes, ct);
            if (!string.IsNullOrEmpty(manifestWriteError)) throw new IOException(manifestWriteError);
            written.Add((manifestFull, manifestBackup, manifestExisted));
        }
        catch (OperationCanceledException)
        {
            Rollback();
            return InstallFail("已取消安装能力包");
        }
        catch (Exception ex)
        {
            Rollback();
            return InstallFail("安装能力包失败：" + ex.Message);
        }

        string message = (existing is null ? "已安装能力：" : "已更新能力：") + plan.PackName + " v" + plan.Version;
        return new CapabilityInstallResult(true, entry, updatedInstalled, string.Empty, message);
    }

    // ---------------------------------------------------------------- uninstall

    public async Task<CapabilityUninstallResult> UninstallPackAsync(string workspace, string packId, CancellationToken ct)
    {
        try
        {
            await _libraryGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return UninstallFail("已取消卸载能力包");
        }
        catch (Exception ex)
        {
            return UninstallFail("卸载能力包失败：" + ex.Message);
        }
        try
        {
            return UninstallPackCoreAsync(workspace, packId, ct);
        }
        catch (OperationCanceledException)
        {
            return UninstallFail("已取消卸载能力包");
        }
        catch (Exception ex)
        {
            return UninstallFail("卸载能力包失败：" + ex.Message);
        }
        finally
        {
            _libraryGate.Release();
        }
    }

    CapabilityUninstallResult UninstallPackCoreAsync(string workspace, string packId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string id = (packId ?? string.Empty).Trim();
        if (id.Length == 0) return UninstallFail("能力包 ID 不能为空");
        string ws = (workspace ?? string.Empty).Trim();
        if (ws.Length == 0 || !Directory.Exists(ws)) return UninstallFail("工作区目录不存在");
        string wsRoot;
        try
        {
            wsRoot = Path.GetFullPath(ws);
        }
        catch
        {
            return UninstallFail("无效的工作区路径");
        }
        if (!TryResolveWorkspaceFile(wsRoot, CapabilityLibrary.ManifestRelativePath, out string manifestFull, out string manifestPathError))
            return UninstallFail(manifestPathError);
        if (FindReparsePoint(wsRoot, CapabilityLibrary.ManifestRelativePath, includeLeaf: true, out _))
            return UninstallFail("安装清单路径包含符号链接或重解析点，已拒绝操作");
        var manifestRead = ReadFileLimited(manifestFull, CapabilityLibrary.MaxManifestBytes);
        if (manifestRead.Error.Length > 0)
            return UninstallFail("读取已安装能力清单失败：" + manifestRead.Error);
        if (!manifestRead.Exists || manifestRead.Bytes is null)
            return UninstallFail("未安装能力：" + id);
        if (!TryDecodeUtf8Text(manifestRead.Bytes, out string? manifestText, out string mDecodeError) || manifestText is null)
            return UninstallFail("已安装能力清单不是合法 UTF-8 文本：" + mDecodeError);
        if (!CapabilityLibrary.TryParseManifest(manifestText, out var installedRaw, out string manifestError))
            return UninstallFail("已安装能力清单损坏：" + manifestError);
        var installed = installedRaw.ToList();
        var entry = CapabilityLibrary.FindInstalled(installed, id);
        if (entry is null) return UninstallFail("未安装能力：" + id);
        if (!CapabilityLibrary.TryPlanUninstall(entry, out var plan, out string planError) || plan is null)
            return UninstallFail(planError);

        // 配置文档预检（仅当能力包声明了 MCP / 插件时）
        byte[]? configBackup = null;
        bool configExisted = false;
        string? configJson = null;
        string configFull = Path.Combine(wsRoot, ExtensionsCatalog.ConfigFileName);
        if (plan.McpName.Length > 0 || plan.PluginName.Length > 0)
        {
            if (FindReparsePoint(wsRoot, ExtensionsCatalog.ConfigFileName, includeLeaf: true, out _))
                return UninstallFail("opencode.json 包含符号链接或重解析点，已拒绝修改");
            var cfgRead = ReadFileLimited(configFull, ExtensionsCatalog.MaxConfigBytes);
            if (cfgRead.Error.Length > 0)
                return UninstallFail("读取 opencode.json 失败：" + cfgRead.Error);
            configExisted = cfgRead.Exists;
            configBackup = cfgRead.Bytes;
            if (configExisted)
            {
                if (!TryDecodeUtf8Text(cfgRead.Bytes!, out string? cfgText, out string cfgDecodeError) || cfgText is null)
                    return UninstallFail("读取 opencode.json 失败：" + cfgDecodeError);
                if (!OpenCodeConfigDocument.TryParse(cfgText, out var doc, out string parseError) || doc is null)
                    return UninstallFail(parseError + "；为避免破坏已有配置，请先修复 opencode.json");
                string uninstallError = CapabilityLibrary.ApplyUninstallFromConfig(doc, plan, out bool changed);
                if (uninstallError.Length > 0) return UninstallFail(uninstallError);
                if (changed)
                {
                    configJson = doc.ToJson();
                    if (Encoding.UTF8.GetByteCount(configJson) > ExtensionsCatalog.MaxConfigBytes)
                        return UninstallFail("opencode.json 超过 " + WorkspaceFiles.FormatSize(ExtensionsCatalog.MaxConfigBytes) + " 大小上限，未写入");
                }
            }
        }

        // 收集待删除文件（只来自清单，且再次校验安全路径 / 重解析点 / 大小）
        int skipped = 0;
        var deletions = new List<(string Full, byte[] Bytes, string Rel)>();
        foreach (string rel in plan.Files)
        {
            if (!TryResolveWorkspaceFile(wsRoot, rel, out string full, out _)) { skipped++; continue; }
            if (FindReparsePoint(wsRoot, rel, includeLeaf: true, out _)) { skipped++; continue; }
            try
            {
                if (!File.Exists(full)) continue;
                long length = new FileInfo(full).Length;
                if (length > CapabilityLibrary.MaxFileBytes) { skipped++; continue; }
                deletions.Add((full, File.ReadAllBytes(full), rel));
            }
            catch
            {
                skipped++;
            }
        }

        var updatedInstalled = installed
            .Where(x => !string.Equals(x.Id, entry.Id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        byte[] manifestBytes = LibraryUtf8NoBom.GetBytes(CapabilityLibrary.SerializeManifest(updatedInstalled));
        if (manifestBytes.Length > CapabilityLibrary.MaxManifestBytes)
            return UninstallFail("已安装能力清单超过 " + WorkspaceFiles.FormatSize(CapabilityLibrary.MaxManifestBytes) + " 大小上限");

        ct.ThrowIfCancellationRequested();
        var touchedConfig = false;
        var deleted = new List<(string Full, byte[] Bytes)>();
        try
        {
            if (configJson is not null)
            {
                string? cfgWriteError = WriteBytesAtomic(configFull, LibraryUtf8NoBom.GetBytes(configJson), ct);
                if (!string.IsNullOrEmpty(cfgWriteError)) throw new IOException(cfgWriteError);
                touchedConfig = true;
            }
            foreach (var (full, bytes, _) in deletions)
            {
                ct.ThrowIfCancellationRequested();
                File.Delete(full);
                deleted.Add((full, bytes));
            }
            string? manifestWriteError = WriteBytesAtomic(manifestFull, manifestBytes, ct);
            if (!string.IsNullOrEmpty(manifestWriteError)) throw new IOException(manifestWriteError);
        }
        catch (OperationCanceledException)
        {
            RollbackUninstall();
            return UninstallFail("已取消卸载能力包");
        }
        catch (Exception ex)
        {
            RollbackUninstall();
            return UninstallFail("卸载能力包失败：" + ex.Message);
        }

        // 清理空目录（不删除 .opencode 本身）与旧能力记录
        foreach (var (_, _, rel) in deletions)
            TryCleanupEmptyParents(wsRoot, rel);

        void RollbackUninstall()
        {
            try
            {
                foreach (var (full, bytes) in deleted)
                {
                    try { WriteBytesAtomicNoCancel(full, bytes); } catch { }
                }
                if (touchedConfig && configExisted && configBackup is not null)
                {
                    try { WriteBytesAtomicNoCancel(configFull, configBackup); } catch { }
                }
                try
                {
                    if (manifestRead.Exists && manifestRead.Bytes is not null)
                        WriteBytesAtomicNoCancel(manifestFull, manifestRead.Bytes);
                    else if (File.Exists(manifestFull))
                        File.Delete(manifestFull);
                }
                catch
                {
                }
            }
            catch
            {
            }
        }

        string message = "已卸载能力：" + (string.IsNullOrWhiteSpace(entry.Name) ? entry.Id : entry.Name);
        if (skipped > 0) message += "（" + skipped + " 个文件已保留）";
        return new CapabilityUninstallResult(true, updatedInstalled, string.Empty, message);
    }

    // ---------------------------------------------------------------- list installed

    public async Task<IReadOnlyList<InstalledCapability>> ListInstalledAsync(string workspace, CancellationToken ct)
    {
        try
        {
            await _libraryGate.WaitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            return Array.Empty<InstalledCapability>();
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            string ws = (workspace ?? string.Empty).Trim();
            if (ws.Length == 0 || !Directory.Exists(ws)) return Array.Empty<InstalledCapability>();
            string wsRoot;
            try
            {
                wsRoot = Path.GetFullPath(ws);
            }
            catch
            {
                return Array.Empty<InstalledCapability>();
            }
            if (!TryResolveWorkspaceFile(wsRoot, CapabilityLibrary.ManifestRelativePath, out string manifestFull, out _))
                return Array.Empty<InstalledCapability>();
            if (FindReparsePoint(wsRoot, CapabilityLibrary.ManifestRelativePath, includeLeaf: true, out _))
                return Array.Empty<InstalledCapability>();
            var read = ReadFileLimited(manifestFull, CapabilityLibrary.MaxManifestBytes);
            if (!read.Exists || read.Error.Length > 0 || read.Bytes is null) return Array.Empty<InstalledCapability>();
            if (!TryDecodeUtf8Text(read.Bytes, out string? text, out _) || text is null) return Array.Empty<InstalledCapability>();
            if (!CapabilityLibrary.TryParseManifest(text, out var installed, out _)) return Array.Empty<InstalledCapability>();
            return installed;
        }
        catch
        {
            return Array.Empty<InstalledCapability>();
        }
        finally
        {
            _libraryGate.Release();
        }
    }

    // ---------------------------------------------------------------- helpers

    static CapabilityInstallResult InstallFail(string error) =>
        new(false, null, Array.Empty<InstalledCapability>(), string.IsNullOrWhiteSpace(error) ? "安装能力包失败" : error, string.Empty);

    static CapabilityUninstallResult UninstallFail(string error) =>
        new(false, Array.Empty<InstalledCapability>(), string.IsNullOrWhiteSpace(error) ? "卸载能力包失败" : error, string.Empty);

    static bool TryResolveWorkspaceFile(string wsRoot, string relativePath, out string fullPath, out string error)
    {
        error = string.Empty;
        fullPath = string.Empty;
        string? resolved = WorkspaceFiles.NormalizeWorkspacePath(wsRoot, relativePath);
        if (resolved is null)
        {
            error = "无效的工作区路径：" + (relativePath ?? string.Empty);
            return false;
        }
        fullPath = resolved;
        return true;
    }

    static bool FindReparsePoint(string wsRoot, string relativePath, bool includeLeaf, out string bad)
    {
        bad = string.Empty;
        string[] segs = (relativePath ?? string.Empty).Replace('\\', '/').Split('/');
        string current = wsRoot;
        int limit = includeLeaf ? segs.Length : segs.Length - 1;
        for (int i = 0; i < limit; i++)
        {
            if (segs[i].Length == 0) continue;
            current = Path.Combine(current, segs[i]);
            try
            {
                bool isDir = Directory.Exists(current);
                bool isFile = File.Exists(current);
                if (!isDir && !isFile) continue;
                var attrs = File.GetAttributes(current);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    bad = current;
                    return true;
                }
                if (i < segs.Length - 1 && !isDir)
                {
                    bad = current;
                    return true;
                }
            }
            catch
            {
            }
        }
        return false;
    }

    static bool EnsureDirectoryFor(string wsRoot, string relativeFilePath, List<string> createdDirs, out string error)
    {
        error = string.Empty;
        string[] segs = relativeFilePath.Replace('\\', '/').Split('/');
        string current = wsRoot;
        for (int i = 0; i < segs.Length - 1; i++)
        {
            current = Path.Combine(current, segs[i]);
            try
            {
                if (File.Exists(current))
                {
                    error = "路径中的目录被同名文件占用：" + relativeFilePath;
                    return false;
                }
                if (Directory.Exists(current))
                {
                    if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    {
                        error = "路径包含符号链接或重解析点：" + relativeFilePath;
                        return false;
                    }
                    continue;
                }
                Directory.CreateDirectory(current);
                createdDirs.Add(current);
            }
            catch (Exception ex)
            {
                error = "创建目录失败：" + ex.Message;
                return false;
            }
        }
        return true;
    }

    static string? WriteBytesAtomic(string fullPath, byte[] bytes, CancellationToken ct)
    {
        string? parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent)) return "目标目录不存在";
        string temp = Path.Combine(parent, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            ct.ThrowIfCancellationRequested();
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, fullPath, overwrite: true);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return "没有权限写入 " + Path.GetFileName(fullPath) + "：" + ex.Message;
        }
        catch (IOException ex)
        {
            return "写入 " + Path.GetFileName(fullPath) + " 失败：" + ex.Message;
        }
        catch (Exception ex)
        {
            return "写入 " + Path.GetFileName(fullPath) + " 失败：" + ex.Message;
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
            }
        }
    }

    static void WriteBytesAtomicNoCancel(string fullPath, byte[] bytes)
    {
        string? parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent) || !Directory.Exists(parent))
        {
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        }
        string temp = Path.Combine(parent ?? Path.GetTempPath(), "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            File.Move(temp, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
            }
        }
    }

    static (bool Exists, byte[]? Bytes, string Error) ReadFileLimited(string fullPath, int maxBytes)
    {
        try
        {
            if (!File.Exists(fullPath)) return (false, null, string.Empty);
            long len = new FileInfo(fullPath).Length;
            if (len > maxBytes)
                return (true, null, Path.GetFileName(fullPath) + " 超过 " + WorkspaceFiles.FormatSize(maxBytes) + " 大小上限");
            return (true, File.ReadAllBytes(fullPath), string.Empty);
        }
        catch (FileNotFoundException)
        {
            return (false, null, string.Empty);
        }
        catch (DirectoryNotFoundException)
        {
            return (false, null, "工作区目录不存在");
        }
        catch (Exception ex)
        {
            return (false, null, "读取 " + Path.GetFileName(fullPath) + " 失败：" + ex.Message);
        }
    }

    static bool TryDecodeUtf8Text(byte[] bytes, out string? text, out string error)
    {
        text = null;
        error = string.Empty;
        int offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        try
        {
            text = LibraryUtf8Strict.GetString(bytes, offset, bytes.Length - offset);
            return true;
        }
        catch (DecoderFallbackException)
        {
            error = "不是合法 UTF-8 文本";
            return false;
        }
    }

    static void TryCleanupEmptyParents(string wsRoot, string relativeFilePath)
    {
        try
        {
            string[] segs = relativeFilePath.Replace('\\', '/').Split('/');
            if (segs.Length <= 2) return;
            string current = wsRoot;
            for (int i = 0; i < segs.Length - 1; i++) current = Path.Combine(current, segs[i]);
            string stop = Path.Combine(wsRoot, segs[0]);
            while (!string.Equals(current, stop, StringComparison.OrdinalIgnoreCase) &&
                   current.StartsWith(wsRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                if (!Directory.Exists(current)) break;
                if (Directory.EnumerateFileSystemEntries(current).Any()) break;
                Directory.Delete(current);
                string? parent = Path.GetDirectoryName(current);
                if (string.IsNullOrEmpty(parent)) break;
                current = parent;
            }
        }
        catch
        {
        }
    }

    static async Task<(byte[]? Bytes, string FinalUrl, string Error)> LibraryDownloadBytesAsync(
        HttpClient http,
        string url,
        int maxBytes,
        CancellationToken ct,
        Action<long, long>? onProgress)
    {
        string current = (url ?? string.Empty).Trim();
        for (int hop = 0; hop <= LibraryMaxRedirects; hop++)
        {
            ct.ThrowIfCancellationRequested();
            if (!UpdateLogic.IsHttpsUrl(current))
                return (null, current, "地址必须是 HTTPS 链接");
            using var req = new HttpRequestMessage(HttpMethod.Get, current);
            req.Headers.TryAddWithoutValidation("User-Agent", "AwaDock-CapabilityLibrary/1.0");
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            int code = (int)resp.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308)
            {
                if (hop == LibraryMaxRedirects)
                    return (null, current, "重定向次数超过 " + LibraryMaxRedirects + " 次");
                Uri? location = resp.Headers.Location;
                if (location is null) return (null, current, "重定向响应缺少 Location");
                Uri baseUri = new Uri(current, UriKind.Absolute);
                Uri target = location.IsAbsoluteUri ? location : new Uri(baseUri, location);
                if (!string.Equals(target.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase) ||
                    string.IsNullOrWhiteSpace(target.Host) || !string.IsNullOrEmpty(target.UserInfo))
                    return (null, current, "重定向目标必须是 HTTPS 地址");
                current = target.AbsoluteUri;
                continue;
            }
            if (!resp.IsSuccessStatusCode)
                return (null, current, "服务器返回 HTTP " + code);

            long? contentLength = resp.Content.Headers.ContentLength;
            if (contentLength is > 0 && contentLength.Value > maxBytes)
                return (null, current, "响应内容超过 " + WorkspaceFiles.FormatSize(maxBytes) + " 大小上限");

            using var stream = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            using var ms = new MemoryStream();
            var buffer = new byte[16384];
            long received = 0;
            long lastPct = -1;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read <= 0) break;
                received += read;
                if (received > maxBytes)
                    return (null, current, "响应内容超过 " + WorkspaceFiles.FormatSize(maxBytes) + " 大小上限");
                ms.Write(buffer, 0, read);
                if (onProgress is not null)
                {
                    long total = contentLength is > 0 ? contentLength.Value : 0;
                    long pct = total > 0 ? Math.Clamp(received * 100 / total, 0, 100) : 0;
                    if (pct != lastPct || total == 0 && received % (64 * 1024) < buffer.Length)
                    {
                        lastPct = pct;
                        onProgress(received, total);
                    }
                }
            }
            return (ms.ToArray(), current, string.Empty);
        }
        return (null, current, "重定向次数超过 " + LibraryMaxRedirects + " 次");
    }
}
