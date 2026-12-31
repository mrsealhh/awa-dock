using System;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Stores;

/// <summary>对话消息 / 链接 / 地址复制与外部链接打开（纯宿主能力封装，便于无头测试注入）。</summary>
public sealed partial class AppStore
{
    /// <summary>把文本写入剪贴板（宿主实现 <see cref="ITextClipboardHost"/> 时）；成功 / 失败均给出轻提示。</summary>
    public async Task<bool> CopyTextAsync(string? text)
    {
        string value = text ?? string.Empty;
        if (value.Length == 0) return false;
        bool ok = false;
        try
        {
            if (_host is ITextClipboardHost clipboard)
                ok = await clipboard.SetTextAsync(value).ConfigureAwait(true);
        }
        catch
        {
            ok = false;
        }
        ShowToast(ok ? T("chat.copy.ok") : T("chat.copy.fail"), ok ? "ok" : "warn");
        return ok;
    }

    /// <summary>仅允许打开 http/https 外部链接；其它协议或非法地址安全忽略。</summary>
    public bool OpenWebLink(string? url)
    {
        string safe = ChatLinkExtractor.NormalizeWebLink(url);
        if (safe.Length == 0) return false;
        OpenLink(safe);
        return true;
    }
}
