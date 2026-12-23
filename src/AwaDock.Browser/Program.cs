using System.Threading.Tasks;
using AwaDock.Services;
using AwAUI.Browser;

namespace AwaDock.Browser;

public static class Program
{
    // 浏览器端（WebAssembly）：离线演示模式，不启动本机进程；同一套 UI 核心与桌面端一致。
    public static Task<int> Main(string[] args)
    {
        return BrowserAppBuilder.Create()
#if DEBUG
            .UseDevToolsPanel()
#endif
            .UseFallbackFont("fonts/NotoSansSC-Medium.ttf")
            .RunApplicationAsync(new App("WebAssembly", new DemoHostServices("Browser")) { StartArgs = args }, args);
    }
}
