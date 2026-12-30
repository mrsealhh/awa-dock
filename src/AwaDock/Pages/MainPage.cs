using System;
using AwAUI.UI;
using AwaDock.Pages;
using AwaDock.Services;
using AwaDock.Stores;

namespace AwaDock.Pages;

/// <summary>宿主页面：持有长生命周期的 <see cref="AppStore"/>，挂载时绑定平台首选项与宿主服务。</summary>
public sealed class MainPage : Component
{
    public string PlatformLabel { get; set; } = "Desktop";
    public IHostServices Host { get; set; } = null!;
    public string[] StartArgs { get; set; } = [];

    AppStore? _store;

    protected override Node Build()
    {
        _store ??= new AppStore();
        return new MainView { Store = _store };
    }

    protected override void OnMount()
    {
        base.OnMount();
        _store ??= new AppStore();
        _store.PlatformLabel = PlatformLabel;
        bool fresh = Array.IndexOf(StartArgs, "--fresh") >= 0;
        if (Platform is not null) Host.AttachPlatform(Platform);
        _store.AttachPreferences(fresh ? null : Platform?.Preferences, Host);
        _store.AttachSessionWindows(Platform);
        _store.AttachTray(Platform, Host);
        if (StartArgs is { Length: > 0 })
        {
            _store.ApplyStartArgs(StartArgs);
            StartArgs = [];
        }
    }

    protected override void OnUnmount()
    {
        _store?.Dispose();
        _store = null;
        base.OnUnmount();
    }
}
