using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>
/// 可选宿主能力：真实探测 MCP 服务器（本地 stdio 进程或远程 Streamable HTTP）。
/// 宿主同时实现 <see cref="IExtensionsHost"/> 与 <see cref="IMcpProbeHost"/> 后，扩展中心可展示探测按钮。
/// </summary>
public interface IMcpProbeHost
{
    /// <summary>
    /// 探测一个 MCP 服务器并返回结果；实现不得抛出异常（错误通过 <see cref="McpProbeResult"/> 的 Error 返回），
    /// 超时 / 取消后应清理其启动的子进程与网络请求。
    /// </summary>
    Task<McpProbeResult> ProbeMcpAsync(McpServer server, CancellationToken ct);
}
