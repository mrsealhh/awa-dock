using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using AwaDock.Services;
using AwaDock.Stores;
using AwAUI.Platform;
using Xunit;

namespace AwaDock.Tests;

public sealed class SidebarUxStoreTests
{
    static AppStore NewStore(PreferencesStore? prefs = null, string workspace = @"F:\gitlab\awa-dock")
    {
        var store = new AppStore { SkipDemoDelay = true, UpdateAutoCheckDelayMs = 600_000 };
        store.AttachPreferences(prefs, new DemoHostServices("Headless", workspace));
        return store;
    }

    [Fact]
    public void SidebarFilter_MatchesTokensAcrossTitleProjectBackendStatusAndArchive_NotBody()
    {
        var store = NewStore();
        try
        {
            // 无筛选时与现有分组视图一致
            var baseline = store.ProjectSessionGroups();
            var unfiltered = store.SidebarProjectGroups();
            Assert.Equal(baseline.Count, unfiltered.Count);
            Assert.Equal(baseline[0].Sessions.Select(s => s.Id), unfiltered[0].Sessions.Select(s => s.Id));
            Assert.Equal(store.ArchivedSessions().Count, store.FilteredArchivedSessions().Count);
            Assert.False(store.HasSidebarFilter);

            // 空白视为无筛选
            store.SetSidebarFilterQuery("   \t ");
            Assert.False(store.HasSidebarFilter);
            Assert.Equal(3, store.SidebarProjectGroups().Single().Sessions.Count);
            store.ClearSidebarFilter();
            Assert.Equal(string.Empty, store.SidebarFilterQuery.Value);

            // 标题 token（中英文、大小写不敏感）
            store.SetSidebarFilterQuery("TOKEN opencode");
            Assert.True(store.HasSidebarFilter);
            var tokenGroups = store.SidebarProjectGroups();
            Assert.Single(tokenGroups);
            Assert.Equal(new[] { "demo-auth" }, tokenGroups[0].Sessions.Select(s => s.Id).ToArray());
            Assert.Equal(1, store.SidebarFilterMatchCount());

            store.SetSidebarFilterQuery("登录");
            Assert.Equal(new[] { "demo-auth" }, store.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());

            // 后端显示名
            store.SetSidebarFilterQuery("claude code");
            Assert.Equal(new[] { "demo-worktree" }, store.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());
            store.SetSidebarFilterQuery("CODEX");
            Assert.Equal(new[] { "demo-review" }, store.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());

            // 项目名与路径
            store.SetSidebarFilterQuery("awa-dock");
            Assert.Equal(3, store.SidebarProjectGroups().Single().Sessions.Count);
            store.SetSidebarFilterQuery(@"F:\gitlab\awa-dock Token");
            Assert.Equal(new[] { "demo-auth" }, store.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());

            // 状态文案（中英文 + 本地化）
            store.SetSidebarFilterQuery("已完成");
            Assert.Equal(3, store.SidebarProjectGroups().Single().Sessions.Count);
            store.Session("demo-review")!.Status.Value = SessionStatus.Running;
            store.SetSidebarFilterQuery("运行中");
            Assert.Equal(new[] { "demo-review" }, store.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());
            store.SetSidebarFilterQuery("running");
            Assert.Equal(new[] { "demo-review" }, store.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());
            store.SetSidebarFilterQuery("done");
            Assert.Equal(2, store.SidebarProjectGroups().Single().Sessions.Count);

            // AND 语义：所有 token 必须同时命中
            store.SetSidebarFilterQuery("token codex");
            Assert.Empty(store.SidebarProjectGroups());
            Assert.Equal(0, store.SidebarFilterMatchCount());

            // 不匹配消息正文（那是 Ctrl+K 全局搜索的职责）
            store.SetSidebarFilterQuery("TokenClient");
            Assert.Empty(store.SidebarProjectGroups());
            Assert.Equal(0, store.SidebarFilterMatchCount());

            // 归档区域同样筛选；归档状态文案可命中
            Assert.True(store.ArchiveSession("demo-review"));
            store.SetSidebarFilterQuery("archived");
            Assert.Empty(store.SidebarProjectGroups());
            Assert.Equal(new[] { "demo-review" }, store.FilteredArchivedSessions().Select(s => s.Id).ToArray());
            Assert.Equal(1, store.FilteredArchivedCount());
            Assert.Equal(1, store.SidebarFilterMatchCount());
            store.SetSidebarFilterQuery("已归档 claude");
            Assert.Empty(store.FilteredArchivedSessions());
            store.SetSidebarFilterQuery("已归档 codex");
            Assert.Equal(new[] { "demo-review" }, store.FilteredArchivedSessions().Select(s => s.Id).ToArray());

            store.ClearSidebarFilter();
            Assert.Equal(store.ArchivedSessions().Count, store.FilteredArchivedSessions().Count);
            Assert.Equal(2, store.SidebarProjectGroups().Single().Sessions.Count);

            // 筛选不改变真实会话 / 活动会话 / 工作区
            store.SetSidebarFilterQuery("opencode");
            Assert.Equal(3, store.Sessions.Value.Count);
            Assert.Equal("demo-auth", store.ActiveChatId.Value);
            Assert.Equal(@"F:\gitlab\awa-dock", store.Workspace.Value);
        }
        finally { store.Dispose(); }
    }

    [Fact]
    public void SidebarPins_SortWithinGroupStable_PersistRoundtrip_ArchiveAndDeleteCleanup()
    {
        var prefs = new MemoryPreferencesStore();
        var store = NewStore(prefs);
        try
        {
            var originalIds = store.Sessions.Value.Select(s => s.Id).ToArray();
            Assert.Equal(new[] { "demo-auth", "demo-worktree", "demo-review" }, originalIds);

            Assert.True(store.ToggleSessionPin("demo-review"));
            Assert.True(store.IsSessionPinned("demo-review"));
            Assert.Equal(1, store.PinnedSessionCount);
            Assert.Contains("已置顶会话", store.Toast.Value);

            // 组内置顶排最前，其余保持原顺序；不改写 Sessions.Value / ProjectSessionGroups
            Assert.Equal(new[] { "demo-review", "demo-auth", "demo-worktree" },
                store.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());
            Assert.Equal(originalIds, store.Sessions.Value.Select(s => s.Id).ToArray());
            Assert.Equal(originalIds, store.ProjectSessionGroups().Single().Sessions.Select(s => s.Id).ToArray());

            // 多个置顶：置顶组内仍按原相对顺序
            Assert.True(store.ToggleSessionPin("demo-worktree"));
            Assert.Equal(new[] { "demo-worktree", "demo-review", "demo-auth" },
                store.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());
            Assert.Equal(2, store.PinnedSessionCount);

            // 筛选 + 置顶组合：命中项里置顶依旧最前
            store.SetSidebarFilterQuery("awa-dock");
            Assert.Equal(new[] { "demo-worktree", "demo-review", "demo-auth" },
                store.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());
            store.ClearSidebarFilter();

            // 归档保留置顶记录；取消归档仍保留置顶并排在最前
            Assert.True(store.ArchiveSession("demo-review"));
            Assert.True(store.IsSessionPinned("demo-review"));
            Assert.DoesNotContain(store.SidebarProjectGroups().Single().Sessions, s => s.Id == "demo-review");
            Assert.True(store.UnarchiveSession("demo-review"));
            Assert.True(store.IsSessionPinned("demo-review"));
            Assert.Equal(new[] { "demo-worktree", "demo-review", "demo-auth" },
                store.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());

            // 持久化 roundtrip
            string pinsJson = prefs.GetString(AppStore.SidebarPinsPreferenceKey, string.Empty) ?? string.Empty;
            Assert.Contains("demo-review", pinsJson);
            Assert.Contains("demo-worktree", pinsJson);
        }
        finally { store.Dispose(); }

        var store2 = NewStore(prefs);
        try
        {
            Assert.Equal(2, store2.PinnedSessionCount);
            Assert.True(store2.IsSessionPinned("demo-review"));
            Assert.True(store2.IsSessionPinned("demo-worktree"));
            Assert.Equal(new[] { "demo-worktree", "demo-review", "demo-auth" },
                store2.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());

            // 删除会话清理置顶并持久化
            Assert.True(store2.DeleteSession("demo-worktree"));
            Assert.False(store2.IsSessionPinned("demo-worktree"));
            Assert.Equal(1, store2.PinnedSessionCount);
            Assert.DoesNotContain("demo-worktree", prefs.GetString(AppStore.SidebarPinsPreferenceKey, string.Empty) ?? string.Empty);

            // 取消置顶
            Assert.False(store2.ToggleSessionPin("demo-review"));
            Assert.False(store2.IsSessionPinned("demo-review"));
            Assert.Equal(0, store2.PinnedSessionCount);
            Assert.Contains("已取消置顶", store2.Toast.Value);
        }
        finally { store2.Dispose(); }
    }

    [Fact]
    public void SidebarPins_LoadPrunesDanglingIds_AndToleratesSimpleList()
    {
        var prefs = new MemoryPreferencesStore();
        prefs.SetString(AppStore.SidebarPinsPreferenceKey, "[\"ghost-id\",\"demo-auth\"]");
        var store = NewStore(prefs);
        try
        {
            Assert.False(store.IsSessionPinned("ghost-id"));
            Assert.True(store.IsSessionPinned("demo-auth"));
            Assert.Equal(1, store.PinnedSessionCount);
            Assert.DoesNotContain("ghost-id", prefs.GetString(AppStore.SidebarPinsPreferenceKey, string.Empty) ?? string.Empty);
        }
        finally { store.Dispose(); }

        var prefs2 = new MemoryPreferencesStore();
        prefs2.SetString(AppStore.SidebarPinsPreferenceKey, "ghost-two\ndemo-review");
        var store2 = NewStore(prefs2);
        try
        {
            Assert.False(store2.IsSessionPinned("ghost-two"));
            Assert.True(store2.IsSessionPinned("demo-review"));
            Assert.Equal(new[] { "demo-review", "demo-auth", "demo-worktree" },
                store2.SidebarProjectGroups().Single().Sessions.Select(s => s.Id).ToArray());
            Assert.Contains("demo-review", prefs2.GetString(AppStore.SidebarPinsPreferenceKey, string.Empty) ?? string.Empty);
        }
        finally { store2.Dispose(); }
    }

    [Fact]
    public void SidebarCollapse_PersistsByNormalizedPath_AndFilterAutoExpandsWithoutLosingState()
    {
        var prefs = new MemoryPreferencesStore();
        prefs.SetString(AppStore.SidebarCollapsedPreferenceKey, "[\"f:/gitlab/AWA-DOCK/\"]");
        var store = NewStore(prefs);
        try
        {
            string projectId = store.CurrentProject!.Id;
            Assert.True(store.IsProjectGroupCollapsed(@"F:\gitlab\awa-dock"));
            Assert.True(store.IsProjectGroupCollapsed(projectId));
            Assert.False(store.IsSidebarGroupExpanded(projectId));

            // 筛选激活时命中的分组自动展开，但持久折叠状态不变
            store.SetSidebarFilterQuery("Token");
            Assert.True(store.IsProjectGroupCollapsed(projectId));
            Assert.True(store.IsSidebarGroupExpanded(projectId));
            var groups = store.SidebarProjectGroups();
            Assert.Single(groups);
            Assert.Equal(new[] { "demo-auth" }, groups[0].Sessions.Select(s => s.Id).ToArray());

            // 清空筛选后恢复折叠状态
            store.ClearSidebarFilter();
            Assert.False(store.IsSidebarGroupExpanded(projectId));
            Assert.True(store.IsProjectGroupCollapsed(@"F:/gitlab/awa-dock/"));

            // 通过 id 展开并持久化
            Assert.False(store.ToggleProjectGroupCollapsed(projectId));
            Assert.False(store.IsProjectGroupCollapsed(@"F:\gitlab\awa-dock"));
            Assert.False(store.IsProjectGroupCollapsed(projectId));

            // 新项目默认展开，折叠按规范化路径记录
            Assert.True(store.ToggleProjectGroupCollapsed(@"C:/work/new-project/"));
            Assert.True(store.IsProjectGroupCollapsed(@"C:\work\new-project"));
            Assert.False(store.IsProjectGroupCollapsed(@"C:\work\another"));
            Assert.True(store.ToggleProjectGroupCollapsed(@"F:\gitlab\awa-dock"));
        }
        finally { store.Dispose(); }

        var store2 = NewStore(prefs);
        try
        {
            Assert.True(store2.IsProjectGroupCollapsed(@"F:\gitlab\awa-dock"));
            Assert.True(store2.IsProjectGroupCollapsed(@"c:/work/NEW-PROJECT"));
            Assert.False(store2.IsProjectGroupCollapsed(@"C:\work\another"));
            Assert.False(store2.IsSidebarGroupExpanded(@"F:\gitlab\awa-dock"));

            // 持久化列表使用规范化路径且可 roundtrip
            string raw = prefs.GetString(AppStore.SidebarCollapsedPreferenceKey, string.Empty) ?? string.Empty;
            Assert.Contains(@"F:\\gitlab\\awa-dock", raw);
        }
        finally { store2.Dispose(); }
    }
}
