using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端应用内更新：查询 GitHub Releases、流式下载 AwaDock.exe、校验 SHA-256，
/// 并通过一个独立的 PowerShell 助手在旧进程退出后替换可执行文件并重启。
/// 全程只使用 System.Text.Json.JsonDocument，保持 NativeAOT 兼容。
/// </summary>
public sealed class UpdateService
{
    const string RepoApiLatest = "https://api.github.com/repos/mrsealhh/awa-dock/releases/latest";
    const string ReleasesPage = "https://github.com/mrsealhh/awa-dock/releases";
    const int CheckTimeoutSeconds = 20;

    static readonly HttpClient Http = CreateHttpClient();

    static HttpClient CreateHttpClient()
    {
        var handler = new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        return client;
    }

    static string UserAgent(string version) => "AwaDock/" + UpdateLogic.NormalizeVersion(version);

    static HttpRequestMessage NewRequest(string url, string currentVersion, bool acceptJson)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        req.Headers.TryAddWithoutValidation("User-Agent", UserAgent(currentVersion));
        if (acceptJson) req.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
        else req.Headers.TryAddWithoutValidation("Accept", "application/octet-stream, */*");
        return req;
    }

    // ---------------------------------------------------------------- check

    public async Task<UpdateCheckResult> CheckForUpdatesAsync(string currentVersion, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(CheckTimeoutSeconds));
        try
        {
            using var req = NewRequest(RepoApiLatest, currentVersion, acceptJson: true);
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);

            if (resp.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
            {
                return Fail("GitHub API 请求过于频繁（可能触发限流），请稍后重试或前往 Releases 页面下载");
            }
            if (!resp.IsSuccessStatusCode)
            {
                int code = (int)resp.StatusCode;
                if (resp.StatusCode == HttpStatusCode.NotFound)
                    return Fail("尚未发布可用的 GitHub Release，请稍后再试");
                return Fail($"检查更新失败（HTTP {code}）");
            }

            string json = await resp.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            if (!TryParseLatestRelease(json, out var release, out string parseError))
                return Fail(parseError);

            bool hasUpdate = UpdateLogic.IsNewer(release!.Version, currentVersion);
            string message = hasUpdate ? $"发现新版本 v{release.Version}" : "已是最新版本";
            return new UpdateCheckResult(true, hasUpdate, release, message);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Fail("检查更新超时，请检查网络后重试");
        }
        catch (OperationCanceledException)
        {
            return Fail("已取消检查更新");
        }
        catch (HttpRequestException)
        {
            return Fail("无法连接 GitHub 更新服务器，请检查网络或代理设置");
        }
        catch (Exception ex)
        {
            return Fail("检查更新失败：" + ex.Message);
        }
    }

    static UpdateCheckResult Fail(string message) => new(true, false, null, message);

    static bool TryParseLatestRelease(string json, out UpdateRelease? release, out string error)
    {
        release = null;
        error = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "更新服务器返回了无法识别的数据";
                return false;
            }

            string tag = GetString(root, "tag_name");
            string version = UpdateLogic.NormalizeVersion(tag);
            if (version.Length == 0)
            {
                error = "无法解析最新版本号";
                return false;
            }

            string title = GetString(root, "name");
            if (title.Length == 0) title = tag.Length > 0 ? tag : "v" + version;
            string notes = GetString(root, "body");
            string htmlUrl = GetString(root, "html_url");
            if (htmlUrl.Length == 0) htmlUrl = ReleasesPage;
            string publishedAt = GetString(root, "published_at");

            string exeUrl = string.Empty;
            string checksumsUrl = string.Empty;
            string digestSha256 = string.Empty;
            long sizeBytes = 0;
            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    if (asset.ValueKind != JsonValueKind.Object) continue;
                    string name = GetString(asset, "name");
                    string url = GetString(asset, "browser_download_url");
                    if (name.Equals(UpdateLogic.ExeFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        exeUrl = url;
                        if (asset.TryGetProperty("size", out var sizeEl) && sizeEl.TryGetInt64(out long size)) sizeBytes = size;
                        string digest = GetString(asset, "digest");
                        digestSha256 = UpdateLogic.NormalizeAssetDigest(digest);
                    }
                    else if (name.Equals(UpdateLogic.CheckSumsFileName, StringComparison.OrdinalIgnoreCase))
                    {
                        checksumsUrl = url;
                    }
                }
            }

            release = new UpdateRelease(
                version,
                tag,
                title,
                notes,
                htmlUrl,
                exeUrl,
                checksumsUrl,
                publishedAt,
                sizeBytes)
            {
                DigestSha256 = digestSha256,
            };
            return true;
        }
        catch (JsonException)
        {
            error = "更新服务器返回的数据格式异常";
            return false;
        }
        catch (Exception ex)
        {
            error = "解析更新信息失败：" + ex.Message;
            return false;
        }
    }

    static string GetString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String) return string.Empty;
        return el.GetString() ?? string.Empty;
    }

    // ---------------------------------------------------------------- download

    static string UpdatesDirectory()
    {
        string? local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
            return Path.Combine(local, "AwaDock", "updates");
        return Path.Combine(Path.GetTempPath(), "AwaDock", "updates");
    }

    public static string TargetPathFor(string version)
    {
        string dir = UpdatesDirectory();
        return Path.Combine(dir, "AwaDock-" + UpdateLogic.SafeFileToken(version) + ".exe");
    }

    public async Task<UpdateDownloadResult> DownloadUpdateAsync(UpdateRelease release, Action<UpdateProgress>? onProgress, CancellationToken ct)
    {
        if (release is null) return new UpdateDownloadResult(false, string.Empty, string.Empty, "没有可下载的版本信息");
        if (string.IsNullOrWhiteSpace(release.ExeUrl))
            return new UpdateDownloadResult(false, string.Empty, string.Empty, "该版本未提供 AwaDock.exe 安装包");
        string assetDigest = UpdateLogic.NormalizeAssetDigest(release.DigestSha256);
        bool hasChecksums = UpdateLogic.IsHttpsUrl(release.ChecksumsUrl);
        if (assetDigest.Length == 0 && !hasChecksums)
            return new UpdateDownloadResult(false, string.Empty, string.Empty, "该版本缺少可用的 SHA-256 校验信息（GitHub 资产 digest 或 SHA256SUMS.txt），无法校验更新包");
        if (!UpdateLogic.IsHttpsUrl(release.ExeUrl))
            return new UpdateDownloadResult(false, string.Empty, string.Empty, "更新包下载地址必须是 HTTPS 链接");
        if (release.SizeBytes > UpdateLogic.MaxUpdateBytes)
            return new UpdateDownloadResult(false, string.Empty, string.Empty, "该版本安装包超过 512 MB 上限，已拒绝下载");

        string dir = UpdatesDirectory();
        string finalPath = TargetPathFor(release.Version);
        string partPath = finalPath + ".part";
        try
        {
            Directory.CreateDirectory(dir);
            try { if (File.Exists(partPath)) File.Delete(partPath); } catch { }

            string version = UpdateLogic.NormalizeVersion(release.Version);
            long received = 0;
            using (var req = NewRequest(release.ExeUrl, version, acceptJson: false))
            using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                if (!resp.IsSuccessStatusCode)
                    return new UpdateDownloadResult(false, string.Empty, string.Empty, $"下载更新失败（HTTP {(int)resp.StatusCode}）");

                long total = resp.Content.Headers.ContentLength ?? release.SizeBytes;
                if (total < 0) total = 0;
                if (total > UpdateLogic.MaxUpdateBytes)
                    return new UpdateDownloadResult(false, string.Empty, string.Empty, "更新包超过 512 MB 上限，已拒绝下载");
                onProgress?.Invoke(new UpdateProgress(0, 0, total, "下载中"));

                var buffer = new byte[81920];
                var sw = Stopwatch.StartNew();
                long lastReportMs = -1000;
                int lastPct = -1;
                using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                {
                    while (true)
                    {
                        int read = await src.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                        if (read <= 0) break;
                        await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                        received += read;
                        if (received > UpdateLogic.MaxUpdateBytes)
                            throw new InvalidDataException("更新包超过 512 MB 上限，已中止下载");
                        int pct = total > 0 ? (int)Math.Clamp(received * 100L / total, 0, 100) : 0;
                        long now = sw.ElapsedMilliseconds;
                        if (now - lastReportMs >= 120 || pct != lastPct && now - lastReportMs >= 60)
                        {
                            lastReportMs = now;
                            lastPct = pct;
                            onProgress?.Invoke(new UpdateProgress(pct, received, total, "下载中"));
                        }
                    }
                    await dst.FlushAsync(ct).ConfigureAwait(false);
                }
                if (received == 0) return new UpdateDownloadResult(false, string.Empty, string.Empty, "下载的更新包为空文件");
                onProgress?.Invoke(new UpdateProgress(100, received, total > 0 ? total : received, "校验中"));
            }

            // 校验信息：优先使用 GitHub Releases 资产自带的 digest（无需额外校验文件）；
            // 旧版本或未返回 digest 时回退到 SHA256SUMS.txt。两者都缺失时拒绝安装。
            string expected = assetDigest;
            if (expected.Length == 0)
            {
                string sumsText;
                using (var req = NewRequest(release.ChecksumsUrl, version, acceptJson: false))
                using (var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
                {
                    if (!resp.IsSuccessStatusCode)
                    {
                        TryDelete(partPath);
                        return new UpdateDownloadResult(false, string.Empty, string.Empty, $"下载校验文件失败（HTTP {(int)resp.StatusCode}）");
                    }
                    sumsText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                }

                expected = UpdateLogic.ParseSha256Sums(sumsText, UpdateLogic.ExeFileName) ?? string.Empty;
                if (expected.Length == 0)
                {
                    TryDelete(partPath);
                    return new UpdateDownloadResult(false, string.Empty, string.Empty, "SHA256SUMS.txt 中未找到 AwaDock.exe 的有效校验值");
                }
            }

            string actual = UpdateLogic.ComputeFileSha256(partPath);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(partPath);
                return new UpdateDownloadResult(false, string.Empty, actual, "SHA-256 校验失败，更新包可能已损坏或被篡改，已删除下载文件");
            }

            try { if (File.Exists(finalPath)) File.Delete(finalPath); } catch { }
            File.Move(partPath, finalPath, overwrite: true);
            _verifiedSha256[finalPath] = actual;
            onProgress?.Invoke(new UpdateProgress(100, received, received, "校验完成"));
            return new UpdateDownloadResult(true, finalPath, actual, "已下载并校验 SHA-256");
        }
        catch (OperationCanceledException)
        {
            TryDelete(partPath);
            return new UpdateDownloadResult(false, string.Empty, string.Empty, "已取消下载更新");
        }
        catch (HttpRequestException)
        {
            TryDelete(partPath);
            return new UpdateDownloadResult(false, string.Empty, string.Empty, "下载更新失败：无法连接网络或下载被中断");
        }
        catch (InvalidDataException ex)
        {
            TryDelete(partPath);
            return new UpdateDownloadResult(false, string.Empty, string.Empty, ex.Message);
        }
        catch (IOException ex)
        {
            TryDelete(partPath);
            return new UpdateDownloadResult(false, string.Empty, string.Empty, "写入更新文件失败：" + ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            TryDelete(partPath);
            return new UpdateDownloadResult(false, string.Empty, string.Empty, "没有权限写入更新目录：" + ex.Message);
        }
        catch (Exception ex)
        {
            TryDelete(partPath);
            return new UpdateDownloadResult(false, string.Empty, string.Empty, "下载更新失败：" + ex.Message);
        }
    }

    static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }

    readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _verifiedSha256 =
        new(StringComparer.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- apply & restart

    static string PsQuote(string s) => "'" + (s ?? string.Empty).Replace("'", "''") + "'";

    static string PowerShellPath()
    {
        string candidate = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
        return File.Exists(candidate) ? candidate : "powershell.exe";
    }

    public Task<bool> ApplyUpdateAndRestartAsync(string downloadedExePath, CancellationToken ct)
    {
        try
        {
            if (!OperatingSystem.IsWindows()) return Task.FromResult(false);
            if (string.IsNullOrWhiteSpace(downloadedExePath) || !File.Exists(downloadedExePath))
                return Task.FromResult(false);
            string? target = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(target)) return Task.FromResult(false);

            string sourceFull = Path.GetFullPath(downloadedExePath);
            string targetFull = Path.GetFullPath(target);
            if (string.Equals(sourceFull, targetFull, StringComparison.OrdinalIgnoreCase))
                return Task.FromResult(false);
            // 安装前二次校验：确认下载后文件未被替换或损坏。
            if (_verifiedSha256.TryGetValue(sourceFull, out string? expectedSha) && expectedSha.Length == 64)
            {
                string recheck = UpdateLogic.ComputeFileSha256(sourceFull);
                if (!string.Equals(recheck, expectedSha, StringComparison.OrdinalIgnoreCase))
                    return Task.FromResult(false);
            }

            string updatesDir = Path.GetDirectoryName(sourceFull) ?? UpdatesDirectory();
            Directory.CreateDirectory(updatesDir);
            string scriptPath = Path.Combine(updatesDir, "apply-update.ps1");
            string backupPath = targetFull + ".bak";
            string logPath = Path.Combine(updatesDir, "apply-update.log");
            int pid = Environment.ProcessId;
            string workingDirectory = Environment.CurrentDirectory;

            string script = BuildApplyScript(pid, targetFull, sourceFull, backupPath, logPath, workingDirectory);
            File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var psi = new ProcessStartInfo
            {
                FileName = PowerShellPath(),
                WorkingDirectory = updatesDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-NonInteractive");
            psi.ArgumentList.Add("-ExecutionPolicy");
            psi.ArgumentList.Add("Bypass");
            psi.ArgumentList.Add("-WindowStyle");
            psi.ArgumentList.Add("Hidden");
            psi.ArgumentList.Add("-File");
            psi.ArgumentList.Add(scriptPath);

            using var proc = Process.Start(psi);
            return Task.FromResult(proc is not null);
        }
        catch
        {
            return Task.FromResult(false);
        }
    }

    static string BuildApplyScript(int pid, string target, string source, string backup, string log, string? workingDirectory = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'SilentlyContinue'");
        sb.AppendLine("$oldPid = " + pid.ToString(System.Globalization.CultureInfo.InvariantCulture));
        sb.AppendLine("$target = " + PsQuote(target));
        sb.AppendLine("$source = " + PsQuote(source));
        sb.AppendLine("$backup = " + PsQuote(backup));
        sb.AppendLine("$log = " + PsQuote(log));
        sb.AppendLine("$workDir = " + PsQuote(string.IsNullOrWhiteSpace(workingDirectory) ? Path.GetDirectoryName(target) ?? string.Empty : workingDirectory));
        sb.AppendLine("function Write-Log([string]$m) { try { Add-Content -LiteralPath $log -Value ((Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' ' + $m) -Encoding UTF8 } catch {} }");
        sb.AppendLine("Write-Log ('helper started; waiting for pid ' + $oldPid)");
        sb.AppendLine("$deadline = (Get-Date).AddSeconds(30)");
        sb.AppendLine("while ((Get-Date) -lt $deadline) {");
        sb.AppendLine("  $p = Get-Process -Id $oldPid -ErrorAction SilentlyContinue");
        sb.AppendLine("  if (-not $p) { break }");
        sb.AppendLine("  Start-Sleep -Milliseconds 250");
        sb.AppendLine("}");
        sb.AppendLine("Start-Sleep -Milliseconds 500");
        sb.AppendLine("$replaced = $false");
        sb.AppendLine("for ($i = 0; $i -lt 20 -and -not $replaced; $i++) {");
        sb.AppendLine("  try {");
        sb.AppendLine("    if (Test-Path -LiteralPath $target) { Copy-Item -LiteralPath $target -Destination $backup -Force -ErrorAction Stop }");
        sb.AppendLine("    Copy-Item -LiteralPath $source -Destination $target -Force -ErrorAction Stop");
        sb.AppendLine("    $replaced = $true");
        sb.AppendLine("  } catch {");
        sb.AppendLine("    Write-Log ('replace retry ' + $i + ': ' + $_.Exception.Message)");
        sb.AppendLine("    Start-Sleep -Milliseconds 500");
        sb.AppendLine("  }");
        sb.AppendLine("}");
        sb.AppendLine("function Start-App {");
        sb.AppendLine("  for ($j = 0; $j -lt 5; $j++) {");
        sb.AppendLine("    try {");
        sb.AppendLine("      if (Test-Path -LiteralPath $workDir) { Start-Process -FilePath $target -WorkingDirectory $workDir -ErrorAction Stop } else { Start-Process -FilePath $target -WorkingDirectory (Split-Path -Parent $target) -ErrorAction Stop }");
        sb.AppendLine("      Write-Log ('started app attempt ' + $j)");
        sb.AppendLine("      return $true");
        sb.AppendLine("    } catch { Write-Log ('start attempt ' + $j + ' failed: ' + $_.Exception.Message); Start-Sleep -Milliseconds 400 }");
        sb.AppendLine("  }");
        sb.AppendLine("  return $false");
        sb.AppendLine("}");
        sb.AppendLine("if ($replaced) {");
        sb.AppendLine("  Write-Log 'replace succeeded; starting new version'");
        sb.AppendLine("  [void](Start-App)");
        sb.AppendLine("} else {");
        sb.AppendLine("  Write-Log 'replace failed; restoring backup'");
        sb.AppendLine("  try { if (Test-Path -LiteralPath $backup) { Copy-Item -LiteralPath $backup -Destination $target -Force -ErrorAction Stop } } catch { Write-Log ('restore failed: ' + $_.Exception.Message) }");
        sb.AppendLine("  [void](Start-App)");
        sb.AppendLine("}");
        return sb.ToString();
    }

    public void ExitForRestart()
    {
        try { Environment.Exit(0); }
        catch { }
    }
}
