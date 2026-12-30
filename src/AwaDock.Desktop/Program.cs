using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Desktop.Services;
using AwaDock.Services;
using AwAUI.Desktop;
using AwAUI.Text;

namespace AwaDock.Desktop;

public static class Program
{
    public static int Main(string[] args)
    {
        // 集成自检：不打开窗口，直接调用真实本机 CLI（用于验证 OpenCode / Claude Code / Codex 事件解析链路）
        if (args.Length > 0 && args[0] == "--agent-check")
            return RunAgentCheckAsync(args).GetAwaiter().GetResult();

        // 本地 MCP stdio 工具网关：AwaDock.exe tool-gateway --workspace <path>
        if (args.Length > 0 && string.Equals(args[0], ToolGateway.GatewayCommandName, StringComparison.OrdinalIgnoreCase))
            return RunToolGateway(args);

        // 内嵌 Noto Sans SC Medium（GB2312 常用字子集）：Windows / macOS / Linux 中文小字号清晰一致。
        byte[] fontBytes = LoadEmbeddedFont("AwaDock.Desktop.Assets.NotoSansSC-Medium.ttf");

        return AwAppBuilder.Create()
            .ConfigureFonts(fonts => fonts.Register(FontSource.FromMemory(fontBytes, 0)))
            // 收紧 AwAUI 渲染缓存硬预算（GPU 32 MiB / 图片 16 MiB / 图层 8 MiB / 栅格 16 MiB / 字形 4 MiB），压低集成显卡私有内存。
            .UseRenderCacheOptions(RenderCacheBudget.Apply)
#if DEBUG
            // DevTools 只在 Debug 构建启用：F12 拾取、Ctrl+Shift+I 面板、--devtools 启动即开
            .UseDevToolsPanel()
#endif
            .RunApplication(new App("Desktop", new DesktopHostServices()) { StartArgs = args }, args);
    }

    static async Task<int> RunAgentCheckAsync(string[] args)
    {
        string backend = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) ? args[1] : "opencode";
        string prompt = args.Length > 2 && !args[2].StartsWith("--", StringComparison.Ordinal) ? args[2] : "Reply with exactly: OK";
        bool twice = Array.IndexOf(args, "--twice") >= 0;
        int cancelMs = 0;
        int ci = Array.IndexOf(args, "--cancel-ms");
        if (ci >= 0 && ci + 1 < args.Length) int.TryParse(args[ci + 1], out cancelMs);
        var lines = new System.Collections.Generic.List<string>();
        using var host = new DesktopHostServices();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(twice ? 180 : 90));
        if (cancelMs > 0) cts.CancelAfter(cancelMs);
        string externalId = string.Empty;
        try
        {
            void Run(string p, ref string ext)
            {
                string current = ext;
                host.RunAgentAsync(new AgentRunRequest(backend, p, Environment.CurrentDirectory, current.Length > 0 ? current : null), ev =>
                {
                    if (ev.Kind == AgentEventKind.SessionInit && ev.ExternalSessionId.Length > 0) current = ev.ExternalSessionId;
                    string text = ev.Text.Length > 160 ? ev.Text[..160] : ev.Text;
                    string output = ev.Output.Length > 160 ? ev.Output[..160] : ev.Output;
                    string extra = ev.Kind switch
                    {
                        AgentEventKind.SubagentUpdate => $" child={ev.CallId} state={ev.State} meta={ev.Meta}",
                        AgentEventKind.SessionInit => $" model={ev.Model}",
                        _ => string.Empty,
                    };
                    lines.Add($"[{ev.Kind}{(ev.Delta ? ":delta" : string.Empty)}] text={text.Replace('\n', '⏎')} tool={ev.ToolRaw} out={output.Replace('\n', '⏎')} tokens={ev.InputTokens}/{ev.OutputTokens}/{ev.CacheRead} cost={ev.CostUsd}{extra}");
                }, cts.Token).GetAwaiter().GetResult();
                ext = current;
            }

            Run(twice ? prompt + " Remember this code word for the next turn: PLUM-42." : prompt, ref externalId);
            if (twice)
            {
                lines.Add("--- TURN 2 (resume " + externalId + ") ---");
                Run("What was the exact code word I asked you to remember? Reply with only that word.", ref externalId);
            }
            lines.Add("RESULT: OK session=" + externalId);
            TryWriteLog(lines);
            return lines.Count > 1 ? 0 : 3;
        }
        catch (OperationCanceledException)
        {
            lines.Add("RESULT: CANCELLED");
            TryWriteLog(lines);
            return 0;
        }
        catch (Exception ex)
        {
            lines.Add("RESULT: ERROR " + ex.GetType().Name + ": " + ex.Message);
            TryWriteLog(lines);
            return 2;
        }
    }

    static int RunToolGateway(string[] args) => RunToolGatewayAsync(args).GetAwaiter().GetResult();

    static async Task<int> RunToolGatewayAsync(string[] args)
    {
        var enc = new System.Text.UTF8Encoding(false);
        string? workspace = null;
        ToolGatewayOptions? options = null;
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] == "--workspace" && i + 1 < args.Length) workspace = args[++i];
            else if (args[i] == "--max-response" && i + 1 < args.Length && int.TryParse(args[++i], out int mr))
                options = (options ?? new ToolGatewayOptions()) with { MaxResponseChars = mr };
            else if (args[i] == "--default-limit" && i + 1 < args.Length && int.TryParse(args[++i], out int dl))
                options = (options ?? new ToolGatewayOptions()) with { DefaultLimit = dl };
            else if (args[i] == "--max-limit" && i + 1 < args.Length && int.TryParse(args[++i], out int ml))
                options = (options ?? new ToolGatewayOptions()) with { MaxLimit = ml };
            else if (args[i] == "--invoke-timeout-ms" && i + 1 < args.Length && int.TryParse(args[++i], out int timeoutMs))
                options = (options ?? new ToolGatewayOptions()) with { InvokeTimeoutMs = timeoutMs };
            else if (args[i] == "--max-invoke-output" && i + 1 < args.Length && int.TryParse(args[++i], out int maxInvokeOutput))
                options = (options ?? new ToolGatewayOptions()) with { MaxInvokeOutputChars = maxInvokeOutput };
            else if (args[i] == "--max-concurrent-invokes" && i + 1 < args.Length && int.TryParse(args[++i], out int maxConcurrent))
                options = (options ?? new ToolGatewayOptions()) with { MaxConcurrentInvokes = maxConcurrent };
        }
        bool includeBuiltIns = Array.IndexOf(args, "--no-builtins") < 0;
        workspace ??= Environment.CurrentDirectory;
        var gateway = ToolGateway.FromWorkspace(workspace, options, includeBuiltIns);
        try
        {
            if (gateway.Manifest.Available)
                Console.Error.WriteLine($"[{ToolGateway.ServerName}] workspace={workspace} tools={gateway.Entries.Count} upstream={gateway.UpstreamServers.Count} manifest={gateway.Manifest.Path}");
            else
                Console.Error.WriteLine($"[{ToolGateway.ServerName}] workspace={workspace} tools={gateway.Entries.Count} upstream={gateway.UpstreamServers.Count} manifest unavailable: {gateway.Manifest.Error}");
            if (gateway.UpstreamConfigError.Length > 0)
                Console.Error.WriteLine($"[{ToolGateway.ServerName}] upstream config warning: {gateway.UpstreamConfigError}");
        }
        catch { }
        try
        {
            using var shutdownCts = new CancellationTokenSource();
            ConsoleCancelEventHandler cancelHandler = (_, e) =>
            {
                e.Cancel = true;
                try { shutdownCts.Cancel(); } catch { }
            };
            Console.CancelKeyPress += cancelHandler;
            try
            {
                using var input = new StreamReader(Console.OpenStandardInput(), enc, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: false);
                using var output = new StreamWriter(Console.OpenStandardOutput(), enc, bufferSize: 4096, leaveOpen: false) { AutoFlush = true, NewLine = "\n" };
                using var writeLock = new SemaphoreSlim(1, 1);
                var pending = new List<Task>();
                string? line;
                while ((line = await input.ReadLineAsync().ConfigureAwait(false)) is not null)
                {
                    string captured = line;
                    pending.Add(ProcessGatewayLineAsync(gateway, captured, output, writeLock, shutdownCts.Token));
                    if (pending.Count >= 64) pending.RemoveAll(t => t.IsCompleted);
                }
                // 输入结束后等待已接收请求完成（tool_invoke 受超时上限约束）；Ctrl+C 会取消正在进行的上游调用。
                await Task.WhenAll(pending).ConfigureAwait(false);
                return 0;
            }
            finally
            {
                try { Console.CancelKeyPress -= cancelHandler; } catch { }
            }
        }
        catch (Exception ex)
        {
            try { Console.Error.WriteLine($"[{ToolGateway.ServerName}] fatal: {ex.Message}"); } catch { }
            return 2;
        }
    }

    static async Task ProcessGatewayLineAsync(ToolGateway gateway, string line, StreamWriter output, SemaphoreSlim writeLock, CancellationToken cancellationToken)
    {
        string? response;
        try
        {
            response = await gateway.HandleLineAsync(line, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try { Console.Error.WriteLine($"[{ToolGateway.ServerName}] error: {ex.Message}"); } catch { }
            return;
        }
        if (response is null) return;
        try
        {
            await writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await output.WriteLineAsync(response.AsMemory()).ConfigureAwait(false);
                await output.FlushAsync().ConfigureAwait(false);
            }
            finally
            {
                writeLock.Release();
            }
        }
        catch (Exception ex)
        {
            try { Console.Error.WriteLine($"[{ToolGateway.ServerName}] write error: {ex.Message}"); } catch { }
        }
    }

    static void TryWriteLog(System.Collections.Generic.List<string> lines)
    {
        try
        {
            string path = Path.Combine(Path.GetTempPath(), "awadock-agent-check.log");
            File.WriteAllLines(path, lines, new System.Text.UTF8Encoding(false));
        }
        catch
        {
        }
    }

    static byte[] LoadEmbeddedFont(string resourceName)
    {
        using Stream? stream = typeof(Program).Assembly.GetManifestResourceStream(resourceName);
        if (stream is null) return [];
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return memory.ToArray();
    }
}
