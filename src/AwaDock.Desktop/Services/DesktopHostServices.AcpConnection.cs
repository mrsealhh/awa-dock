using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

/// <summary>
/// 桌面端 ACP 持久连接接入：同一会话跨回合复用进程，取消时优先优雅收尾，
/// 连接异常时淘汰并在下一轮自动恢复；同时实现可选连接控制接口（检查 / 重连 / 断开）。
/// </summary>
public sealed partial class DesktopHostServices
{
    static string ResolveAcpWorkspace(string? workspace)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(workspace) && Directory.Exists(workspace))
                return Path.GetFullPath(workspace);
        }
        catch
        {
        }
        return Environment.CurrentDirectory;
    }

    static string? NormalizeAcpExternalSessionId(string? externalSessionId)
    {
        if (string.IsNullOrWhiteSpace(externalSessionId)) return null;
        string trimmed = externalSessionId.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }

    AcpConnectionKey AcpKey(string backendId, string cwd, string? externalSessionId) =>
        AcpConnectionKey.Create(backendId, cwd, externalSessionId, OperatingSystem.IsWindows());

    async Task RunAcpTurnAsync(AgentRunRequest request, Action<AgentEvent> onEvent, CancellationToken ct)
    {
        string cwd = ResolveAcpWorkspace(request.Workspace);
        string? externalSessionId = NormalizeAcpExternalSessionId(request.ExternalSessionId);
        var requestKey = AcpKey(request.BackendId, cwd, externalSessionId);
        using var lease = await _acpConnections.AcquireKeyAsync(requestKey, ct).ConfigureAwait(false);

        AcpConnectionManager.Entry? entry = externalSessionId is not null
            ? _acpConnections.TryAcquireActive(requestKey)
            : null;
        AcpConnectionManager.GateLease? cacheLease = null;
        AcpProcessClient? startingClient = null;
        try
        {
            if (entry is null)
            {
                startingClient = AcpProcessClient.Start(request.BackendId, cwd, onEvent, request.PermissionHandler);
                var info = await startingClient.InitializeAsync(ct).ConfigureAwait(false);
                var setup = await startingClient.OpenSessionAsync(info, externalSessionId, ct).ConfigureAwait(false);
                startingClient.AttachSession(setup.SessionId);
                string model = setup.ModelDisplay;
                if (model.Length == 0 && externalSessionId is null)
                    model = info.DisplayName + (info.AgentVersion.Length > 0 ? " " + info.AgentVersion : string.Empty);
                var cacheKey = AcpKey(request.BackendId, cwd, setup.SessionId);
                // 新会话 / 回落新建会话的键可能与请求键不同：同时锁住实际会话键，保证本轮期间同会话的配置/重连/断开被串行化。
                if (cacheKey != requestKey)
                    cacheLease = await _acpConnections.AcquireKeyAsync(cacheKey, ct).ConfigureAwait(false);
                entry = _acpConnections.Register(cacheKey, startingClient, setup, model, active: true);
                startingClient = null; // 所有权移交连接缓存
            }

            var activeEntry = entry;
            activeEntry.Client.BindTurnCallbacks(onEvent, request.PermissionHandler);
            onEvent(new AgentEvent(
                AgentEventKind.SessionInit,
                ExternalSessionId: activeEntry.Setup.SessionId,
                Model: activeEntry.ModelDisplay,
                ConfigOptions: activeEntry.Setup.ConfigOptions));

            AcpPromptOutcome outcome;
            try
            {
                outcome = await activeEntry.Client.PromptAsync(activeEntry.Setup.SessionId, request.Prompt, ct).ConfigureAwait(false);
                // OpenCode 的子 Agent 可能在 prompt 响应之后继续输出并回流结果：等它们安静下来再结束本轮。
                await activeEntry.Client.WaitForQuiescenceAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (!activeEntry.Client.IsAlive) EvictAcpEntry(activeEntry);
                else _acpConnections.Touch(activeEntry);
                throw;
            }
            catch (AcpRemoteException)
            {
                // 协议层远程错误（例如模型拒绝）不代表连接损坏，保留缓存供下一轮继续复用。
                if (!activeEntry.Client.IsAlive) EvictAcpEntry(activeEntry);
                else _acpConnections.Touch(activeEntry);
                throw;
            }
            catch (Exception ex)
            {
                bool alive = activeEntry.Client.IsAlive;
                if (!alive) EvictAcpEntry(activeEntry);
                else _acpConnections.Touch(activeEntry);
                if (!alive)
                    throw new InvalidOperationException("ACP 连接已断开，请稍后重试（下一轮会自动重建连接）。", ex);
                throw;
            }

            onEvent(new AgentEvent(AgentEventKind.Done,
                Text: outcome.IsError ? "Agent 拒绝继续（" + outcome.StopReason + "）" : string.Empty,
                IsError: outcome.IsError));
        }
        finally
        {
            if (startingClient is not null)
            {
                try { await startingClient.DisposeAsync().ConfigureAwait(false); } catch { }
            }
            if (entry is not null)
            {
                _acpConnections.Touch(entry);
                _acpConnections.ReleaseActive(entry);
            }
            if (cacheLease is not null)
            {
                try { cacheLease.Dispose(); } catch { }
            }
        }
    }

    void EvictAcpEntry(AcpConnectionManager.Entry entry)
    {
        try { _ = _acpConnections.RemoveEntryAsync(entry); } catch { }
    }

    static IReadOnlyList<AcpConfigOption> PatchConfigOptions(IReadOnlyList<AcpConfigOption> source, string configId, string value)
    {
        var patched = new List<AcpConfigOption>(source.Count);
        foreach (var opt in source)
            patched.Add(string.Equals(opt.Id, configId, StringComparison.Ordinal) ? opt with { CurrentValue = value } : opt);
        return patched;
    }

    /// <summary>
    /// 切换已有 ACP 会话的配置项：优先复用该会话的存活连接；没有缓存连接时短暂拉起进程恢复会话，
    /// 发送 session/set_config_option 后关闭临时进程。返回 Agent 下发的完整 configOptions。
    /// </summary>
    public async Task<AcpConfigChangeResult> SetAcpConfigOptionAsync(string backendId, string workspace, string sessionId, string configId, string value, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
            return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "会话尚未建立，请先发送一条消息");
        if (!UseAcp(backendId))
            return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "当前后端不支持 ACP 会话配置");
        string cwd = ResolveAcpWorkspace(workspace);
        try
        {
            var key = AcpKey(backendId, cwd, sessionId);
            using var lease = await _acpConnections.AcquireKeyAsync(key, ct).ConfigureAwait(false);
            var entry = _acpConnections.TryAcquireActive(key);
            if (entry is not null)
            {
                try
                {
                    entry.Client.BindTurnCallbacks(_ => { }, null);
                    var result = await entry.Client.SetConfigOptionAsync(entry.Setup.SessionId, configId, value, ct).ConfigureAwait(false);
                    var previousOptions = entry.Setup.ConfigOptions;
                    var finalOptions = result.ConfigOptions;
                    bool patched = false;
                    if (result.Ok && finalOptions.Count == 0 && previousOptions.Count > 0)
                    {
                        // 某些 Agent 不在 set_config_option 结果里回传配置列表：本地按已有列表补齐当前值。
                        finalOptions = PatchConfigOptions(previousOptions, configId, value);
                        patched = true;
                    }
                    if (result.Ok)
                    {
                        string nextModel = AcpProtocol.ModelValueOf(finalOptions);
                        if (nextModel.Length == 0) nextModel = entry.ModelDisplay;
                        _acpConnections.UpdateSetup(
                            entry,
                            entry.Setup with { ConfigOptions = finalOptions, ModelDisplay = nextModel },
                            nextModel);
                    }
                    return patched
                        ? new AcpConfigChangeResult(true, finalOptions, string.Empty)
                        : result;
                }
                catch (OperationCanceledException)
                {
                    if (!entry.Client.IsAlive) EvictAcpEntry(entry);
                    throw;
                }
                catch (Exception)
                {
                    if (!entry.Client.IsAlive) EvictAcpEntry(entry);
                    throw;
                }
                finally
                {
                    _acpConnections.Touch(entry);
                    _acpConnections.ReleaseActive(entry);
                }
            }

            await using var client = AcpProcessClient.Start(backendId, cwd, _ => { });
            var info = await client.InitializeAsync(ct).ConfigureAwait(false);
            var setup = await client.ResumeSessionAsync(info, sessionId, ct).ConfigureAwait(false);
            if (setup is null)
                return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "无法恢复会话，请重新发送一条消息后再试");
            var tempResult = await client.SetConfigOptionAsync(setup.SessionId, configId, value, ct).ConfigureAwait(false);
            if (tempResult.Ok && tempResult.ConfigOptions.Count == 0 && setup.ConfigOptions.Count > 0)
            {
                // 某些 Agent 不在 set_config_option 结果里回传配置列表：本地按恢复时的列表补齐当前值。
                return new AcpConfigChangeResult(true, PatchConfigOptions(setup.ConfigOptions, configId, value), string.Empty);
            }
            return tempResult;
        }
        catch (OperationCanceledException)
        {
            return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "已取消切换配置");
        }
        catch (Exception ex)
        {
            return new AcpConfigChangeResult(false, Array.Empty<AcpConfigOption>(), "切换配置失败：" + ex.Message);
        }
    }

    // ---------------------------------------------------------------- IAcpConnectionControlHost

    public async Task<AcpConnectionReconnectResult> ReconnectAcpSessionAsync(string backendId, string workspace, string? externalSessionId, CancellationToken ct)
    {
        if (!UseAcp(backendId))
            return AcpConnectionReconnectResult.Fail("当前后端不支持 ACP 会话连接");
        string cwd = ResolveAcpWorkspace(workspace);
        string? ext = NormalizeAcpExternalSessionId(externalSessionId);
        if (ext is null)
        {
            try
            {
                // 仅重置本地连接状态，不创建孤儿进程；下一条消息会创建新会话。
                await DisconnectAcpMatchingAsync(backendId, cwd, null, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return AcpConnectionReconnectResult.Fail("已取消重连");
            }
            catch (Exception)
            {
                return AcpConnectionReconnectResult.Fail("重置 ACP 连接失败");
            }
            return AcpConnectionReconnectResult.Success(false, null, "连接已重置，下一条消息将创建新会话");
        }

        var key = AcpKey(backendId, cwd, ext);
        AcpProcessClient? client = null;
        try
        {
            using var lease = await _acpConnections.AcquireKeyAsync(key, ct).ConfigureAwait(false);
            await _acpConnections.RemoveKeyAsync(key).ConfigureAwait(false);
            client = AcpProcessClient.Start(backendId, cwd, _ => { });
            var info = await client.InitializeAsync(ct).ConfigureAwait(false);
            var setup = await client.ResumeSessionAsync(info, ext, ct).ConfigureAwait(false);
            if (setup is null)
            {
                string stderr = SafeAcpDiagnostic(client.StderrSummary);
                try { await client.DisposeAsync().ConfigureAwait(false); } catch { }
                client = null;
                string message = stderr.Length > 0
                    ? "无法恢复 ACP 会话：" + stderr
                    : "无法恢复 ACP 会话：Agent 未提供可用的 session/resume 或 session/load。";
                return AcpConnectionReconnectResult.Fail(message);
            }
            client.AttachSession(setup.SessionId);
            var cacheKey = AcpKey(backendId, cwd, setup.SessionId);
            _acpConnections.Register(cacheKey, client, setup, setup.ModelDisplay, active: false);
            client = null;
            return AcpConnectionReconnectResult.Success(true, setup.ConfigOptions, "已重新连接 ACP 会话");
        }
        catch (OperationCanceledException)
        {
            if (client is not null) { try { await client.DisposeAsync().ConfigureAwait(false); } catch { } }
            return AcpConnectionReconnectResult.Fail("已取消重连");
        }
        catch (Exception ex)
        {
            string stderr = client is not null ? SafeAcpDiagnostic(client.StderrSummary) : string.Empty;
            if (client is not null) { try { await client.DisposeAsync().ConfigureAwait(false); } catch { } }
            string message = "重新连接 ACP 会话失败：" + SafeAcpDiagnostic(ex.Message, 300);
            if (stderr.Length > 0) message += "（stderr：" + stderr + "）";
            return AcpConnectionReconnectResult.Fail(message);
        }
    }

    public Task<bool> IsAcpSessionConnectedAsync(string backendId, string workspace, string? externalSessionId)
    {
        string? ext = NormalizeAcpExternalSessionId(externalSessionId);
        if (ext is null || !UseAcp(backendId)) return Task.FromResult(false);
        string cwd = ResolveAcpWorkspace(workspace);
        return Task.FromResult(_acpConnections.HasLive(AcpKey(backendId, cwd, ext)));
    }

    public Task DisconnectAcpSessionAsync(string backendId, string workspace, string? externalSessionId, CancellationToken ct)
    {
        string cwd = ResolveAcpWorkspace(workspace);
        string? ext = NormalizeAcpExternalSessionId(externalSessionId);
        return DisconnectAcpMatchingAsync(backendId, cwd, ext, ct);
    }

    async Task DisconnectAcpMatchingAsync(string backendId, string cwd, string? externalSessionId, CancellationToken ct)
    {
        if (externalSessionId is not null)
        {
            var key = AcpKey(backendId, cwd, externalSessionId);
            using var lease = await _acpConnections.AcquireKeyAsync(key, ct).ConfigureAwait(false);
            await _acpConnections.RemoveKeyAsync(key).ConfigureAwait(false);
            return;
        }
        var normalized = AcpKey(backendId, cwd, string.Empty);
        var keys = _acpConnections.MatchingKeys(k =>
            string.Equals(k.BackendId, normalized.BackendId, StringComparison.Ordinal) &&
            string.Equals(k.Workspace, normalized.Workspace, StringComparison.Ordinal));
        for (int i = 0; i < keys.Count; i++)
        {
            var key = keys[i];
            using var lease = await _acpConnections.AcquireKeyAsync(key, ct).ConfigureAwait(false);
            await _acpConnections.RemoveKeyAsync(key).ConfigureAwait(false);
        }
    }

    static string SafeAcpDiagnostic(string? text, int max = 500)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var sb = new StringBuilder(Math.Min(max + 1, text.Length));
        for (int i = 0; i < text.Length; i++)
        {
            char ch = text[i];
            if (ch == '\r' || ch == '\n' || ch == '\t')
            {
                if (sb.Length > 0 && sb[^1] != ' ') sb.Append(' ');
            }
            else if (!char.IsControl(ch))
            {
                sb.Append(ch);
            }
            if (sb.Length >= max)
            {
                sb.Append('…');
                break;
            }
        }
        return sb.ToString().Trim();
    }

    // ---------------------------------------------------------------- 生命周期清理

    /// <summary>同步尽力释放并终止全部 ACP 连接（宿主退出 / 重启 / 测试清理调用）。</summary>
    public void DisposeAcpConnections()
    {
        try { _acpConnections.DisposeAllBestEffort(); } catch { }
    }

    /// <summary>立即释放空闲 ACP 连接缓存（内存与缓存手动清理入口调用）；运行中的连接保持不动。</summary>
    public int TrimAcpConnections()
    {
        try { return _acpConnections.TrimIdleConnectionsNow(); } catch { return 0; }
    }

    public void Dispose()
    {
        DisposeTray();
        DisposeAcpConnections();
        try { AppDomain.CurrentDomain.ProcessExit -= OnDesktopProcessExit; } catch { }
    }

    void DisposeTray()
    {
        var tray = _tray;
        _tray = null;
        if (tray is null) return;
        try { tray.Dispose(); } catch { }
    }

    void OnDesktopProcessExit(object? sender, EventArgs e)
    {
        // 进程退出前同步移除托盘图标并结束 STA 线程，避免遗留幽灵图标。
        DisposeTray();
        DisposeAcpConnections();
    }
}
