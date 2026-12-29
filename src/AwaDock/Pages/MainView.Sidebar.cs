using AwaDock.Stores;
using AwAUI.UI;

namespace AwaDock.Pages;

/// <summary>v2.5 左侧栏：会话筛选与项目分组折叠交互（保持 MainView.awaui.cs 全局键盘/拖拽逻辑独立）。</summary>
public partial class MainView
{
    void OnSidebarFilterInput(InputEvent e) => Store.SetSidebarFilterQuery(e.Value);

    void OnSidebarFilterKey(KeyEvent e)
    {
        if (e.IsComposing) return;
        if (e.Key is "Escape" or "Esc")
        {
            e.PreventDefault();
            e.StopPropagation();
            Store.ClearSidebarFilter();
        }
    }

    void OnSidebarFilterClear(PointerEvent e)
    {
        e.StopPropagation();
        Store.ClearSidebarFilter();
    }

    void OnProjectCollapse(PointerEvent e, ProjectSessionGroup g)
    {
        e.StopPropagation();
        Store.ToggleProjectGroupCollapsed(g.Id);
    }
}
