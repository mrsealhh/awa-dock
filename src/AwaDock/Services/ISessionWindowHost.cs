using AwaDock.Stores;

namespace AwaDock.Services;

/// <summary>
/// 会话独立 OS 窗口宿主抽象：Desktop 用 AwAUI.UI.Window 创建真正的多窗口；
/// Browser / Headless 使用 <see cref="NullSessionWindowHost"/> 或测试注入 fake。
/// 每个 sessionId 在宿主侧保持单例，重复 detach 只激活 / 置前已有窗口。
/// </summary>
public interface ISessionWindowHost
{
    bool IsSupported { get; }
    bool IsOpen(string sessionId);
    bool ShowSession(AppStore store, string sessionId);
    bool ActivateSession(string sessionId);
    bool CloseSession(string sessionId);
    void CloseAll();
}

/// <summary>无多窗口能力（Browser / Headless）或未接入宿主时的安全空实现。</summary>
public sealed class NullSessionWindowHost : ISessionWindowHost
{
    public static readonly NullSessionWindowHost Instance = new();

    public bool IsSupported => false;
    public bool IsOpen(string sessionId) => false;
    public bool ShowSession(AppStore store, string sessionId) => false;
    public bool ActivateSession(string sessionId) => false;
    public bool CloseSession(string sessionId) => false;
    public void CloseAll() { }
}
