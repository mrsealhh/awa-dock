using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Services;

/// <summary>
/// 可选宿主能力：扩展中心（MCP / Skills / Plugins）。
/// 桌面端读写工作区 opencode.json 并发现本机 Skills；演示 / 浏览器宿主使用内存样例数据。
/// </summary>
public interface IExtensionsHost
{
    /// <summary>读取工作区扩展配置、Skills 与插件快照；配置缺失时返回 Exists=false，损坏时通过 Error 返回说明。</summary>
    Task<ExtensionsSnapshot> LoadExtensionsAsync(string workspace, CancellationToken ct);

    /// <summary>原子执行一次扩展配置变更并返回最新快照；配置损坏或校验失败时不覆盖原文件。</summary>
    Task<ExtensionsMutationResult> SaveExtensionsAsync(string workspace, ExtensionsConfigMutation mutation, CancellationToken ct);
}
