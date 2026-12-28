using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;
using AwAUI.UI;

namespace AwaDock.Stores;

public sealed partial class AppStore
{
    // ---------------------------------------------------------------- MCP 资源读取 / 提示获取

    public const string McpCallUnsupportedMessage = "当前宿主不支持读取 MCP 资源或获取提示";
    public const string McpCallBusyMessage = "已有 MCP 资源 / 提示请求正在进行，请稍候";
    public const string McpCallWriteBusyMessage = "配置正在保存，请稍后再读取 MCP 资源或提示";

    public State<string> McpResourcePreviewServer { get; } = new(string.Empty);
    public State<string> McpResourcePreviewUri { get; } = new(string.Empty);
    public State<McpResourceReadResult?> McpResourcePreview { get; } = new((McpResourceReadResult?)null);
    public State<bool> McpResourceLoading { get; } = new(false);
    public State<string> McpResourceError { get; } = new(string.Empty);

    public State<string> McpPromptPreviewServer { get; } = new(string.Empty);
    public State<string> McpPromptPreviewName { get; } = new(string.Empty);
    public State<McpPromptResult?> McpPromptPreview { get; } = new((McpPromptResult?)null);
    public State<bool> McpPromptLoading { get; } = new(false);
    public State<string> McpPromptError { get; } = new(string.Empty);
    public State<IReadOnlyDictionary<string, string>> McpPromptArgValues { get; } =
        new((IReadOnlyDictionary<string, string>)new Dictionary<string, string>(StringComparer.Ordinal));

    int _mcpDetailGate;
    int _mcpResourceEpoch;
    int _mcpPromptEpoch;
    CancellationTokenSource? _mcpDetailCts;

    static string PromptArgKey(string? serverId, string? promptName, string? argName) =>
        (serverId ?? string.Empty).Trim() + "\u001f" + (promptName ?? string.Empty).Trim() + "\u001f" + (argName ?? string.Empty).Trim();

    void ReportMcpCallUnsupported(bool prompt)
    {
        string message = McpCallUnsupportedMessage;
        if (prompt) McpPromptError.Value = message;
        else McpResourceError.Value = message;
        ShowToast(message, "warn");
    }

    void CancelMcpDetailCts()
    {
        var cts = _mcpDetailCts;
        if (cts is null) return;
        try { cts.Cancel(); } catch { }
    }

    void DisposeMcpDetailCts(CancellationTokenSource? cts)
    {
        if (cts is null) return;
        if (ReferenceEquals(_mcpDetailCts, cts)) _mcpDetailCts = null;
        try { cts.Dispose(); } catch { }
    }

    public string McpPromptArgumentValue(string? serverId, string? promptName, string? argName)
    {
        var map = McpPromptArgValues.Value;
        if (map is null) return string.Empty;
        return map.TryGetValue(PromptArgKey(serverId, promptName, argName), out string? value) ? value ?? string.Empty : string.Empty;
    }

    public void SetMcpPromptArgument(string? serverId, string? promptName, string? argName, string? value)
    {
        if (_disposed) return;
        if (string.IsNullOrWhiteSpace(argName) || string.IsNullOrWhiteSpace(promptName)) return;
        string key = PromptArgKey(serverId, promptName, argName);
        string text = value ?? string.Empty;
        if (text.Length > McpProtocol.MaxPromptArgumentValueChars) text = text[..McpProtocol.MaxPromptArgumentValueChars];
        var map = McpPromptArgValues.Value;
        var next = map is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(map, StringComparer.Ordinal);
        if (text.Length == 0) next.Remove(key);
        else next[key] = text;
        McpPromptArgValues.Value = next;
    }

    /// <summary>按提示声明的参数列表，收集当前已填写的参数值（空值不传递）。</summary>
    public IReadOnlyDictionary<string, string> McpPromptArgumentsFor(string? serverId, McpPromptInfo? prompt)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        if (prompt is null) return map;
        var args = prompt.ArgumentItems;
        for (int i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg is null || string.IsNullOrWhiteSpace(arg.Name)) continue;
            string value = McpPromptArgumentValue(serverId, prompt.Name, arg.Name);
            if (value.Length > 0) map[arg.Name] = value;
        }
        return map;
    }

    public void CloseMcpResourcePreview()
    {
        _mcpResourceEpoch++;
        if (McpResourceLoading.Value) CancelMcpDetailCts();
        McpResourcePreviewServer.Value = string.Empty;
        McpResourcePreviewUri.Value = string.Empty;
        McpResourcePreview.Value = null;
        McpResourceLoading.Value = false;
        McpResourceError.Value = string.Empty;
    }

    public void CloseMcpPromptPreview()
    {
        _mcpPromptEpoch++;
        if (McpPromptLoading.Value) CancelMcpDetailCts();
        McpPromptPreviewServer.Value = string.Empty;
        McpPromptPreviewName.Value = string.Empty;
        McpPromptPreview.Value = null;
        McpPromptLoading.Value = false;
        McpPromptError.Value = string.Empty;
    }

    void ClearMcpDetailForServer(string? serverName)
    {
        string key = (serverName ?? string.Empty).Trim();
        if (key.Length == 0) return;
        if (string.Equals(McpResourcePreviewServer.Value, key, StringComparison.Ordinal) ||
            string.Equals(McpPromptPreviewServer.Value, key, StringComparison.Ordinal))
        {
            ClearMcpDetailState();
            return;
        }
        var map = McpPromptArgValues.Value;
        if (map is null || map.Count == 0) return;
        var next = new Dictionary<string, string>(StringComparer.Ordinal);
        bool changed = false;
        string prefix = key + "\u001f";
        foreach (var pair in map)
        {
            if (pair.Key.StartsWith(prefix, StringComparison.Ordinal))
            {
                changed = true;
                continue;
            }
            next[pair.Key] = pair.Value;
        }
        if (changed) McpPromptArgValues.Value = next;
    }

    void ClearMcpDetailState()
    {
        _mcpResourceEpoch++;
        _mcpPromptEpoch++;
        CancelMcpDetailCts();
        McpResourcePreviewServer.Value = string.Empty;
        McpResourcePreviewUri.Value = string.Empty;
        McpResourcePreview.Value = null;
        McpResourceLoading.Value = false;
        McpResourceError.Value = string.Empty;
        McpPromptPreviewServer.Value = string.Empty;
        McpPromptPreviewName.Value = string.Empty;
        McpPromptPreview.Value = null;
        McpPromptLoading.Value = false;
        McpPromptError.Value = string.Empty;
        McpPromptArgValues.Value = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// 读取指定 MCP 的资源内容（resources/read）。已有请求进行中时会被拦截；关闭预览或重载配置会取消迟到结果。
    /// 返回结果同时写入 <see cref="McpResourcePreview"/>，失败时写入 <see cref="McpResourceError"/>。
    /// </summary>
    public async Task<McpResourceReadResult?> ReadMcpResourceAsync(string serverId, string resourceUri)
    {
        if (_disposed) return null;
        string serverName = (serverId ?? string.Empty).Trim();
        string uri = (resourceUri ?? string.Empty).Trim();
        if (serverName.Length == 0 || uri.Length == 0)
        {
            McpResourceError.Value = "资源标识无效";
            return null;
        }
        if (_host is not IMcpProbeHost host)
        {
            ReportMcpCallUnsupported(prompt: false);
            return null;
        }
        if (ExtensionsBusy.Value)
        {
            McpResourceError.Value = McpCallWriteBusyMessage;
            ShowToast(McpCallWriteBusyMessage, "warn");
            return null;
        }
        if (Interlocked.CompareExchange(ref _mcpDetailGate, 1, 0) != 0)
        {
            McpResourceError.Value = McpCallBusyMessage;
            ShowToast(McpCallBusyMessage, "warn");
            return null;
        }
        int epoch = _mcpResourceEpoch;
        var cts = new CancellationTokenSource();
        _mcpDetailCts = cts;
        try
        {
            var server = FindMcpServer(serverName);
            McpResourcePreviewServer.Value = serverName;
            McpResourcePreviewUri.Value = uri;
            McpResourcePreview.Value = null;
            McpResourceError.Value = string.Empty;
            if (server is null)
            {
                McpResourceError.Value = "未找到 MCP 服务器：" + serverName;
                McpResourceLoading.Value = false;
                return null;
            }
            McpResourceLoading.Value = true;
            McpResourceReadResult? result;
            try
            {
                result = await host.ReadMcpResourceAsync(CloneMcpServer(server), uri, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                result = McpResourceReadResult.Failure("读取资源已取消");
            }
            catch (Exception ex)
            {
                string message = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                result = McpResourceReadResult.Failure("读取资源失败：" + message);
            }
            if (_disposed || Volatile.Read(ref _mcpResourceEpoch) != epoch) return null;
            result ??= McpResourceReadResult.Failure("读取资源未返回结果");
            if (result.IsOk)
            {
                McpResourcePreview.Value = result;
                McpResourceError.Value = string.Empty;
            }
            else
            {
                McpResourcePreview.Value = null;
                McpResourceError.Value = result.Error.Length > 0 ? result.Error : "读取资源失败";
            }
            return result;
        }
        finally
        {
            if (!_disposed && Volatile.Read(ref _mcpResourceEpoch) == epoch)
                McpResourceLoading.Value = false;
            DisposeMcpDetailCts(cts);
            Interlocked.Exchange(ref _mcpDetailGate, 0);
        }
    }

    /// <summary>
    /// 获取指定 MCP 提示（prompts/get），arguments 为 null 或空时不传参数。
    /// 返回结果同时写入 <see cref="McpPromptPreview"/>，失败时写入 <see cref="McpPromptError"/>。
    /// </summary>
    public async Task<McpPromptResult?> GetMcpPromptAsync(string serverId, string promptName, IReadOnlyDictionary<string, string>? arguments = null)
    {
        if (_disposed) return null;
        string serverName = (serverId ?? string.Empty).Trim();
        string name = (promptName ?? string.Empty).Trim();
        if (serverName.Length == 0 || name.Length == 0)
        {
            McpPromptError.Value = "提示标识无效";
            return null;
        }
        if (_host is not IMcpProbeHost host)
        {
            ReportMcpCallUnsupported(prompt: true);
            return null;
        }
        if (ExtensionsBusy.Value)
        {
            McpPromptError.Value = McpCallWriteBusyMessage;
            ShowToast(McpCallWriteBusyMessage, "warn");
            return null;
        }
        if (Interlocked.CompareExchange(ref _mcpDetailGate, 1, 0) != 0)
        {
            McpPromptError.Value = McpCallBusyMessage;
            ShowToast(McpCallBusyMessage, "warn");
            return null;
        }
        var argCopy = new Dictionary<string, string>(StringComparer.Ordinal);
        if (arguments is not null)
        {
            foreach (var pair in arguments)
            {
                if (argCopy.Count >= McpProtocol.MaxPromptGetArguments) break;
                string key = (pair.Key ?? string.Empty).Trim();
                if (key.Length == 0) continue;
                string value = pair.Value ?? string.Empty;
                if (value.Length > McpProtocol.MaxPromptArgumentValueChars) value = value[..McpProtocol.MaxPromptArgumentValueChars];
                argCopy[key] = value;
            }
        }
        int epoch = _mcpPromptEpoch;
        var cts = new CancellationTokenSource();
        _mcpDetailCts = cts;
        try
        {
            var server = FindMcpServer(serverName);
            McpPromptPreviewServer.Value = serverName;
            McpPromptPreviewName.Value = name;
            McpPromptPreview.Value = null;
            McpPromptError.Value = string.Empty;
            if (server is null)
            {
                McpPromptError.Value = "未找到 MCP 服务器：" + serverName;
                McpPromptLoading.Value = false;
                return null;
            }
            McpPromptLoading.Value = true;
            McpPromptResult? result;
            try
            {
                result = await host.GetMcpPromptAsync(CloneMcpServer(server), name, argCopy, cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                result = McpPromptResult.Failure("获取提示已取消");
            }
            catch (Exception ex)
            {
                string message = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
                result = McpPromptResult.Failure("获取提示失败：" + message);
            }
            if (_disposed || Volatile.Read(ref _mcpPromptEpoch) != epoch) return null;
            result ??= McpPromptResult.Failure("获取提示未返回结果");
            if (result.IsOk)
            {
                McpPromptPreview.Value = result;
                McpPromptError.Value = string.Empty;
            }
            else
            {
                McpPromptPreview.Value = null;
                McpPromptError.Value = result.Error.Length > 0 ? result.Error : "获取提示失败";
            }
            return result;
        }
        finally
        {
            if (!_disposed && Volatile.Read(ref _mcpPromptEpoch) == epoch)
                McpPromptLoading.Value = false;
            DisposeMcpDetailCts(cts);
            Interlocked.Exchange(ref _mcpDetailGate, 0);
        }
    }
}
