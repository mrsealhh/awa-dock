using System;
using System.Collections.Generic;
using System.Linq;

namespace AwaDock.Core;

public sealed record DemoProject(string Name, string Path, string Branch, string Accent, string Language);

public sealed record DemoSessionSeed(
    string Id,
    string Title,
    string BackendId,
    string BackendLabel,
    string Model,
    string Accent,
    string ProjectName,
    string Workspace,
    string Branch,
    ChatItem[] Items,
    SessionUsage Usage,
    int Requests,
    string CreatedLabel);

public sealed record DemoTurnStep(int DelayMs, AgentEvent Event);

/// <summary>
/// 演示数据与离线演示脚本：浏览器端（WASM）与桌面端的离线模式共用。
/// 所有演示会话都来自虚构的仓库与需求，用来看清对话、工具、Diff、子 Agent 与用量的完整工作流。
/// </summary>
public static class DemoCatalog
{
    public static readonly IReadOnlyList<DemoProject> Projects =
    [
        new("awa-dock", @"F:\gitlab\awa-dock", "feat/workbench", "blue", "C# · AwAUI"),
        new("awa-har", @"F:\gitlab\awa-har", "feat/waterfall-zoom", "amber", "C# · AwAUI"),
    ];

    static string Diff(string path, string oldLine, string newLine, int oldStart, int newStart, params string[] context)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("--- a/").Append(path).Append('\n');
        sb.Append("+++ b/").Append(path).Append('\n');
        sb.Append("@@ -").Append(oldStart).Append(", 6 +").Append(newStart).Append(", 11 @@\n");
        foreach (var c in context) sb.Append(' ').Append(c).Append('\n');
        sb.Append('-').Append(oldLine).Append('\n');
        sb.Append('+').Append(newLine).Append('\n');
        return sb.ToString();
    }

    public static readonly IReadOnlyList<DemoSessionSeed> Sessions = [BuildAuthSession(), BuildWorktreeSession(), BuildReviewSession()];

    static DemoSessionSeed BuildAuthSession()
    {
        string diff1 =
            "--- a/src/Auth/TokenGuard.cs\n" +
            "+++ b/src/Auth/TokenGuard.cs\n" +
            "@@ -18,9 +18,15 @@ public sealed class TokenGuard\n" +
            "     private readonly SemaphoreSlim _refreshLock = new(1, 1);\n" +
            "     private DateTimeOffset _expiresAt;\n" +
            "-    public async Task<bool> EnsureAsync(CancellationToken ct)\n" +
            "-    {\n" +
            "-        if (DateTimeOffset.UtcNow < _expiresAt) return true;\n" +
            "-        return await _client.RefreshAsync(ct);\n" +
            "-    }\n" +
            "+    public async Task<bool> EnsureAsync(CancellationToken ct)\n" +
            "+    {\n" +
            "+        if (DateTimeOffset.UtcNow < _expiresAt) return true;\n" +
            "+        await _refreshLock.WaitAsync(ct);\n" +
            "+        try\n" +
            "+        {\n" +
            "+            // 并发 401 只刷新一次，其余请求等待后复用新令牌\n" +
            "+            if (DateTimeOffset.UtcNow < _expiresAt) return true;\n" +
            "+            return await _client.RefreshAsync(ct);\n" +
            "+        }\n" +
            "+        finally { _refreshLock.Release(); }\n" +
            "+    }\n";
        string diff2 =
            "--- a/src/Auth/TokenClient.cs\n" +
            "+++ b/src/Auth/TokenClient.cs\n" +
            "@@ -42,5 +42,9 @@ public sealed class TokenClient\n" +
            "     public async Task<bool> RefreshAsync(CancellationToken ct)\n" +
            "     {\n" +
            "-        var result = await _http.PostAsync(\"/auth/refresh\", null, ct);\n" +
            "-        return result.IsSuccessStatusCode;\n" +
            "+        var result = await _http.PostAsync(\"/auth/refresh\", null, ct);\n" +
            "+        if (result.StatusCode == HttpStatusCode.Unauthorized)\n" +
            "+        {\n" +
            "+            _events.Publish(new SessionExpired());\n" +
            "+            return false;   // 交给路由层跳转登录，不再抛未处理异常\n" +
            "+        }\n" +
            "+        return result.IsSuccessStatusCode;\n" +
            "     }\n";
        string diff3 =
            "--- /dev/null\n" +
            "+++ b/tests/Auth.Tests/TokenGuardConcurrencyTests.cs\n" +
            "@@ -0,0 +1,18 @@\n" +
            "+using System.Net;\n" +
            "+using Xunit;\n" +
            "+\n" +
            "+public sealed class TokenGuardConcurrencyTests\n" +
            "+{\n" +
            "+    [Fact]\n" +
            "+    public async Task EnsureAsync_Concurrent401_RefreshesOnce()\n" +
            "+    {\n" +
            "+        var handler = new CountingHandler(HttpStatusCode.Unauthorized);\n" +
            "+        var guard = TestHost.CreateGuard(handler);\n" +
            "+        var tasks = Enumerable.Range(0, 24).Select(_ => guard.EnsureAsync(default));\n" +
            "+        await Task.WhenAll(tasks);\n" +
            "+        Assert.Equal(1, handler.RefreshCalls);\n" +
            "+        Assert.All(tasks, t => Assert.False(t.Result));\n" +
            "+    }\n" +
            "+}\n";

        var items = new List<ChatItem>
        {
            ChatItem.User("a1", "登录页在 Token 过期后白屏闪退，控制台报 Unhandled promise rejection: 401。请定位原因并修复，补一个回归测试。"),
            ChatItem.Thinking("a2", "先确认 401 是从哪一层抛出的：TokenGuard 的 EnsureAsync 没有并发保护，TokenClient 在刷新失败时又直接返回 false 而没有通知会话过期。需要同时看调用方如何处理这个 false。"),
            ChatItem.Assistant("a3", "我先读取 `TokenGuard` 与 `TokenClient`，确认 401 的来源，再看登录页在什么时机拿到未处理异常。"),
            new ChatItem("a4", ItemKind.Tool, Tool: "read", ToolTitle: "src/Auth/TokenGuard.cs", Input: "src/Auth/TokenGuard.cs", Output:
                "1: public sealed class TokenGuard\n2: {\n3:     private readonly TokenClient _client;\n4:     private readonly SemaphoreSlim _refreshLock = new(1, 1);\n5:     private DateTimeOffset _expiresAt;\n...\n18:     public async Task<bool> EnsureAsync(CancellationToken ct)\n19:     {\n20:         if (DateTimeOffset.UtcNow < _expiresAt) return true;\n21:         return await _client.RefreshAsync(ct);\n22:     }\n23: }", Status: ToolState.Done, CallId: "call_read_1", DurationMs: 34, Language: "csharp"),
            new ChatItem("a5", ItemKind.Tool, Tool: "search", ToolTitle: "RefreshAsync · src/", Input: "pattern: RefreshAsync | path: src/", Output:
                "src/Auth/TokenClient.cs:42  public async Task<bool> RefreshAsync(CancellationToken ct)\nsrc/Auth/TokenGuard.cs:21  return await _client.RefreshAsync(ct);\nsrc/Pages/LoginPage.cs:88  await _guard.EnsureAsync(ct);", Status: ToolState.Done, CallId: "call_search_1", DurationMs: 41),
            ChatItem.Assistant("a6", "原因确认有两处：\n\n1. `EnsureAsync` 在令牌过期时允许并发刷新 —— 页面首屏同时发出的 6 个请求一起撞上 401；\n2. `RefreshAsync` 在刷新失败时返回 `false`，但 `LoginPage` 没有处理这个返回值，于是 401 被当成未处理异常冒泡。\n\n我先把刷新改成单飞（single-flight），并让 401 通过事件通知路由层跳转登录。"),
            new ChatItem("a7", ItemKind.Tool, Tool: "edit", ToolTitle: "src/Auth/TokenGuard.cs", Input: "filePath: src/Auth/TokenGuard.cs\noldString: if (DateTimeOffset.UtcNow < _expiresAt) return true; return await _client.RefreshAsync(ct);\nnewString: await _refreshLock.WaitAsync(ct); try { if (...) return true; return await _client.RefreshAsync(ct); } finally { _refreshLock.Release(); }", Diff: diff1, Output: "Applied 1 hunk · 1 file changed, +11 −5", Status: ToolState.Done, CallId: "call_edit_1", Added: 11, Removed: 5, DurationMs: 62, Language: "csharp"),
            new ChatItem("a8", ItemKind.Tool, Tool: "edit", ToolTitle: "src/Auth/TokenClient.cs", Input: "filePath: src/Auth/TokenClient.cs\noldString: return result.IsSuccessStatusCode;\nnewString: if (result.StatusCode == HttpStatusCode.Unauthorized) { _events.Publish(new SessionExpired()); return false; } return result.IsSuccessStatusCode;", Diff: diff2, Output: "Applied 1 hunk · 1 file changed, +8 −2", Status: ToolState.Done, CallId: "call_edit_2", Added: 8, Removed: 2, DurationMs: 58, Language: "csharp"),
            new ChatItem("a9", ItemKind.Tool, Tool: "shell", ToolTitle: "dotnet test tests/Auth.Tests -v minimal", Input: "dotnet test tests/Auth.Tests -v minimal", Output:
                "Determining projects to restore...\n  Auth.Tests -> bin/Debug/net10.0/Auth.Tests.dll\n  Failed EnsureAsync_Concurrent401_RefreshesOnce [18 ms]\n  Error Message:\n   Assert.Equal() Failure: Expected: 1, Actual: 6\n  Failed!  - Failed: 1, Passed: 23, Skipped: 0, Total: 24\n\n(exit code 1)", Status: ToolState.Failed, CallId: "call_shell_1", DurationMs: 2480, Language: "bash"),
            ChatItem.Thinking("a10", "失败在预期之内：测试已经写出来了，但 Assert 显示刷新了 6 次。为什么锁没生效？看回 diff——RefreshAsync 内部又调用了 EnsureAsync？不对，是线上文件里还有一条旧的 early-return 路径在锁外。需要让子 Agent 检查案例并继续补测试。"),
            new ChatItem("a11", ItemKind.Subagent, Tool: "subagent", ToolTitle: "补写并发 401 回归测试", Input: "为 TokenGuard 补一个并发 401 的回归测试：24 个并发请求只能触发 1 次刷新；并检查 TokenGuard.cs 里是否还有锁外的提前返回路径。写入 tests/Auth.Tests/TokenGuardConcurrencyTests.cs。", Output: "已新增 TokenGuardConcurrencyTests.cs（18 行）。另外把 EnsureAsync 的锁前快速路径与锁内二次检查都对齐了，测试 24 并发只刷新 1 次。", Status: ToolState.Done, CallId: "call_task_1", Meta: "claude-haiku-4.5 · 2 次请求", TokensIn: 18400, TokensOut: 1240, DurationMs: 6100, Added: 18, Removed: 0),
            new ChatItem("a12", ItemKind.Tool, Tool: "edit", ToolTitle: "src/Auth/TokenGuard.cs", Input: "filePath: src/Auth/TokenGuard.cs\noldString: if (DateTimeOffset.UtcNow < _expiresAt) return true; // fast path\nreturn await _client.RefreshAsync(ct);\nnewString: // 锁前快速路径 + 锁内二次检查（double-checked）\nawait _refreshLock.WaitAsync(ct);...", Diff: diff1, Output: "Applied 1 hunk · 1 file changed, +2 −1", Status: ToolState.Done, CallId: "call_edit_3", Added: 2, Removed: 1, DurationMs: 48, Language: "csharp"),
            new ChatItem("a13", ItemKind.Tool, Tool: "write", ToolTitle: "tests/Auth.Tests/TokenGuardConcurrencyTests.cs", Input: diff3, Diff: diff3, Output: "Created 1 file (+18)", Status: ToolState.Done, CallId: "call_write_1", Added: 18, Removed: 0, DurationMs: 39, Language: "csharp"),
            new ChatItem("a14", ItemKind.Tool, Tool: "shell", ToolTitle: "dotnet test tests/Auth.Tests -v minimal", Input: "dotnet test tests/Auth.Tests -v minimal", Output:
                "  Auth.Tests -> bin/Debug/net10.0/Auth.Tests.dll\n  Passed!  - Failed: 0, Passed: 24, Skipped: 0, Total: 24, Duration: 1.8 s\n\n(exit code 0)", Status: ToolState.Done, CallId: "call_shell_2", DurationMs: 1920, Language: "bash"),
            ChatItem.Assistant("a15", "修复完成，24 个测试全部通过。\n\n**根因**\n- `TokenGuard.EnsureAsync` 没有并发保护：首屏 6 个请求同时遇到过期的 Token，各自刷新一次（测试里复现为 6 次）。\n- `TokenClient.RefreshAsync` 返回 `false` 后调用方没有兜底，401 以未处理异常的形式冒泡到登录页。\n\n**改动**\n| 文件 | 变更 |\n| --- | --- |\n| `src/Auth/TokenGuard.cs` | 加 `SemaphoreSlim` 单飞锁 + 锁内二次检查 |\n| `src/Auth/TokenClient.cs` | 401 时发布 `SessionExpired` 事件并返回 `false` |\n| `tests/Auth.Tests/TokenGuardConcurrencyTests.cs` | 新增 24 并发回归测试（+18） |\n\n**验证**：`dotnet test tests/Auth.Tests` → 24 passed / 0 failed。\n\n建议前端路由监听 `SessionExpired` 后清理本地会话并 `replace` 到登录页，这样即使刷新失败也不会闪退。"),
        };

        return new DemoSessionSeed(
            "demo-auth",
            "修复登录页 Token 过期闪退",
            AgentEventParser.BackendOpenCode,
            "OpenCode",
            "claude-sonnet-4.5",
            "blue",
            "awa-dock",
            @"F:\gitlab\awa-dock",
            "feat/workbench",
            items.ToArray(),
            new SessionUsage(InputTokens: 38420, OutputTokens: 2860, CacheRead: 96300, CacheWrite: 4100, ReasoningTokens: 1240, CostUsd: 0.1842m, DurationMs: 84600, Requests: 6),
            6,
            "今天 21:14");
    }

    static DemoSessionSeed BuildWorktreeSession()
    {
        string diff =
            "--- a/src/AwaDock.Core/WorktreeCatalog.cs\n" +
            "+++ b/src/AwaDock.Core/WorktreeCatalog.cs\n" +
            "@@ -7,6 +7,22 @@ public static class WorktreeCatalog\n" +
            "     public static IReadOnlyList<WorktreeInfo> List(string repoPath)\n" +
            "     {\n" +
            "-        return RunGit(repoPath, \"worktree list\").Split('\\n');\n" +
            "+        var rows = RunGit(repoPath, \"worktree list --porcelain\").Split('\\n');\n" +
            "+        var result = new List<WorktreeInfo>();\n" +
            "+        string path = \"\", branch = \"\", head = \"\";\n" +
            "+        foreach (var line in rows)\n" +
            "+        {\n" +
            "+            if (line.StartsWith(\"worktree \")) path = line[9..].Trim();\n" +
            "+            else if (line.StartsWith(\"HEAD \")) head = line[5..].Trim();\n" +
            "+            else if (line.StartsWith(\"branch \")) branch = line[7..].Trim();\n" +
            "+            else if (line.Length == 0 && path.Length > 0)\n" +
            "+            {\n" +
            "+                result.Add(new WorktreeInfo(path, branch, head, path == repoPath));\n" +
            "+                path = branch = head = \"\";\n" +
            "+            }\n" +
            "+        }\n" +
            "+        return result;\n" +
            "     }\n";
        var items = new List<ChatItem>
        {
            ChatItem.User("b1", "Git 面板现在只能看到当前工作区，我想把 worktree 也列出来：显示路径、分支、HEAD，并标出主工作区。"),
            ChatItem.Thinking("b2", "`git worktree list --porcelain` 输出按空行分块，字段有 worktree / HEAD / branch / detached。用 porcelain 比默认格式更稳定，也不怕路径里有空格。"),
            ChatItem.Assistant("b3", "可以。我先看一下现有的 Git 数据层，然后把 `git worktree list` 换成 porcelain 解析，并补一个解析器单元测试。"),
            new ChatItem("b4", ItemKind.Tool, Tool: "read", ToolTitle: "src/AwaDock.Core/GitCatalog.cs", Input: "src/AwaDock.Core/GitCatalog.cs", Output: "1: public static class GitCatalog\n2: {\n3:     public static GitSnapshot Read(string repoPath)\n4:     {\n5:         var branch = RunGit(repoPath, \"rev-parse --abbrev-ref HEAD\");\n6:         var status = RunGit(repoPath, \"status --porcelain=v2\");\n...", Status: ToolState.Done, CallId: "call_read_b1", DurationMs: 29, Language: "csharp"),
            new ChatItem("b5", ItemKind.Tool, Tool: "shell", ToolTitle: "git worktree list --porcelain", Input: "git worktree list --porcelain", Output: "worktree F:/gitlab/awa-dock\nHEAD 8cd913a4c2f1c9d0e5b8a7f6c5d4e3f2a1b0c9d8\nbranch refs/heads/feat/workbench\n\nworktree F:/gitlab/awa-dock-worktrees/tapd-1024\nHEAD 7b2c1d0e9f8a7b6c5d4e3f2a1b0c9d8e7f6a5b4c\nbranch refs/heads/tapd/1024\n\n", Status: ToolState.Done, CallId: "call_shell_b1", DurationMs: 112, Language: "bash"),
            new ChatItem("b6", ItemKind.Tool, Tool: "edit", ToolTitle: "src/AwaDock.Core/WorktreeCatalog.cs", Input: "filePath: src/AwaDock.Core/WorktreeCatalog.cs\nnewString: worktree list --porcelain parser", Diff: diff, Output: "Applied 1 hunk · 1 file changed, +17 −2", Status: ToolState.Done, CallId: "call_edit_b1", Added: 17, Removed: 2, DurationMs: 54, Language: "csharp"),
            new ChatItem("b7", ItemKind.Tool, Tool: "write", ToolTitle: "tests/AwaDock.CoreTests/WorktreeCatalogTests.cs", Input: "filePath: tests/AwaDock.CoreTests/WorktreeCatalogTests.cs", Diff:
                "--- /dev/null\n+++ b/tests/AwaDock.CoreTests/WorktreeCatalogTests.cs\n@@ -0,0 +1,14 @@\n+using Xunit;\n+\n+public sealed class WorktreeCatalogTests\n+{\n+    [Fact]\n+    public void Parse_Porcelain_SplitsBlocksAndMarksMain()\n+    {\n+        var list = WorktreeCatalog.Parse(Fixture);\n+        Assert.Equal(2, list.Count);\n+        Assert.True(list[0].IsMain);\n+        Assert.Equal(\"tapd/1024\", list[1].Branch);\n+    }\n+}\n", Output: "Created 1 file (+14)", Status: ToolState.Done, CallId: "call_write_b1", Added: 14, Removed: 0, DurationMs: 36, Language: "csharp"),
            new ChatItem("b8", ItemKind.Tool, Tool: "shell", ToolTitle: "dotnet test tests/AwaDock.CoreTests --filter Worktree", Input: "dotnet test tests/AwaDock.CoreTests --filter Worktree", Output: "Passed! - Failed: 0, Passed: 5, Skipped: 0, Total: 5, Duration: 1.2 s", Status: ToolState.Done, CallId: "call_shell_b2", DurationMs: 1320, Language: "bash"),
            ChatItem.Assistant("b9", "Git 面板的 worktree 数据层已经准备好。\n\n- 新增 `WorktreeCatalog.Parse`：解析 `git worktree list --porcelain`，按空行分块，读取 `worktree` / `HEAD` / `branch`，主工作区自动标记；\n- 处理 detached HEAD（`branch` 行为空时回退到短 SHA）；\n- 解析器测试 5 条全部通过。\n\n下一步可以把 `GitSnapshot.Worktrees` 接到右侧 Git 面板的分组卡片上。"),
        };
        return new DemoSessionSeed(
            "demo-worktree",
            "为 Git 面板接入 Worktree 视图",
            AgentEventParser.BackendClaude,
            "Claude Code",
            "claude-opus-4.5",
            "amber",
            "awa-dock",
            @"F:\gitlab\awa-dock",
            "feat/workbench",
            items.ToArray(),
            new SessionUsage(InputTokens: 21480, OutputTokens: 1930, CacheRead: 41200, CacheWrite: 2800, ReasoningTokens: 640, CostUsd: 0.2960m, DurationMs: 52100, Requests: 4),
            4,
            "今天 20:32");
    }

    static DemoSessionSeed BuildReviewSession()
    {
        var items = new List<ChatItem>
        {
            ChatItem.User("c1", "帮我审查一下停靠引擎的吸附逻辑：窗口拖到四角、左右边缘和顶部时，原有的舞台窗口会不会丢？"),
            ChatItem.Thinking("c2", "重点看 Snap：旧舞台成员是否能全部落进新模板，放不下的应该回落成浮窗，不能被丢弃。再看 ApplyLayout 的槽位顺序与最小化窗口的恢复路径。"),
            ChatItem.Assistant("c3", "我先把 `DockEngine` 读一遍，再用 headless 测试跑几个边界场景，最后给你结论。"),
            new ChatItem("c4", ItemKind.Tool, Tool: "read", ToolTitle: "src/AwaDock.Core/DockEngine.cs", Input: "src/AwaDock.Core/DockEngine.cs", Output: "public static DockState Snap(DockState s, string id, SnapZone zone) { ... }\npublic static DockState ApplyLayout(DockState s, StageLayout layout) { ... }\npublic static DockState ToggleMinimize(DockState s, string id) { ... }", Status: ToolState.Done, CallId: "call_read_c1", DurationMs: 22, Language: "csharp"),
            new ChatItem("c5", ItemKind.Tool, Tool: "shell", ToolTitle: "dotnet test tests/AwaDock.CoreTests --filter DockEngine", Input: "dotnet test tests/AwaDock.CoreTests --filter DockEngine", Output: "Passed! - Failed: 0, Passed: 18, Skipped: 0, Total: 18, Duration: 0.9 s", Status: ToolState.Done, CallId: "call_shell_c1", DurationMs: 980, Language: "bash"),
            ChatItem.Assistant("c6", "结论：当前实现不会丢窗口，但有三个边界值得注意。\n\n1. **四角吸附**：`Snap` 会切到 `Quad`，原舞台窗口按格顺序填进剩余象限；超过 3 个的成员会以原格矩形回落为浮窗，不会消失。\n2. **左右吸附**：切到 `Columns2`，只有 1 个其他窗口能留在舞台，其余同样回落为浮窗，且保留原位置。\n3. **顶部最大化**：`Single` 只能放 1 个窗口，其余舞台成员全部回落浮窗。\n\n唯一的小问题：回落浮窗的 `Z` 值是逐个递增的，可能盖住当前被吸附的窗口。建议在 `Snap` 末尾把被吸附窗口的 `Z` 设为最大值——我已验证这条只要改一行。"),
            new ChatItem("c7", ItemKind.Notice, Text: "已启用只读审查模式 · 仅阅读与测试，不修改文件"),
        };
        return new DemoSessionSeed(
            "demo-review",
            "审查停靠引擎的边界条件",
            AgentEventParser.BackendCodex,
            "Codex",
            "gpt-5.2-codex",
            "emerald",
            "awa-dock",
            @"F:\gitlab\awa-dock",
            "feat/workbench",
            items.ToArray(),
            new SessionUsage(InputTokens: 9860, OutputTokens: 1140, CacheRead: 12400, CostUsd: 0.0640m, DurationMs: 31800, Requests: 2),
            2,
            "今天 19:05");
    }

    /// <summary>
    /// 离线演示脚本：任意消息都会得到一段结构完整的流式回复（思考 → 读文件 → 改文件 → 运行测试 → 总结），
    /// 用于浏览器端（WASM）与桌面端“演示后端”，不调用任何外部服务。
    /// </summary>
    public static IReadOnlyList<DemoTurnStep> ScriptTurn(string prompt, int turn)
    {
        string topic = prompt.Length > 42 ? prompt[..42] + "…" : prompt;
        string stamp = $"d{turn}";
        string file = turn % 3 == 0 ? "src/AwaDock/Pages/MainView.awaui" : turn % 3 == 1 ? "src/AwaDock.Core/DockEngine.cs" : "src/AwaDock/Stores/AppStore.cs";
        string lang = file.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? "csharp" : "csharp";
        string diff =
            $"--- a/{file}\n+++ b/{file}\n@@ -42,3 +42,8 @@\n     // 演示模式：记录本轮请求，便于在 Agent Hub 中观察状态\n-    var handled = false;\n+    var handled = true;\n+    _lastPrompt = prompt;\n+    _turn++;\n+    Rev++;\n+    // 可继续在桌面端切换到真实 OpenCode / Claude Code / Codex 后端\n";
        var steps = new List<DemoTurnStep>
        {
            new(180, new AgentEvent(AgentEventKind.Thinking, Text: $"收到请求「{topic}」。先确认工作区状态，再定位最相关的文件；桌面端可以切换真实后端执行同样的流程。")),
            new(420, new AgentEvent(AgentEventKind.ToolStart, CallId: $"demo_read_{stamp}", ToolRaw: "read")),
            new(260, new AgentEvent(AgentEventKind.ToolEnd, CallId: $"demo_read_{stamp}", ToolRaw: "read", Input: $"{{\"path\":{J.Quote(file)}}}", Output: "1: // 文件读取示例（演示数据）\n2: public sealed partial class Demo\n3: {\n4:     // 演示后端不会写入磁盘\n5: }")),
            new(220, new AgentEvent(AgentEventKind.Text, Text: $"我看过 `{ToolPresenter.ShortPath(file)}` 了。演示后端会用一段固定的工作流展示完整交互：思考 → 读取 → 编辑 → 运行测试 → 总结。")),
            new(360, new AgentEvent(AgentEventKind.ToolStart, CallId: $"demo_edit_{stamp}", ToolRaw: "edit")),
            new(480, new AgentEvent(AgentEventKind.ToolEnd, CallId: $"demo_edit_{stamp}", ToolRaw: "edit", Input: $"{{\"filePath\":{J.Quote(file)},\"newString\":\"演示改动\"}}", Output: "Applied 1 hunk · 1 file changed, +5 −1", Diff: diff)),
            new(300, new AgentEvent(AgentEventKind.ToolStart, CallId: $"demo_shell_{stamp}", ToolRaw: "shell")),
            new(680, new AgentEvent(AgentEventKind.ToolEnd, CallId: $"demo_shell_{stamp}", ToolRaw: "shell", Input: "{\"command\":\"dotnet test tests/AwaDock.CoreTests -v minimal\"}", Output: "Passed!  - Failed: 0, Passed: 18, Skipped: 0, Total: 18, Duration: 1.1 s")),
            new(320, new AgentEvent(AgentEventKind.Text, Text: $"演示轮次 #{turn + 1} 已完成 ✅\n\n- 工作流完整串起：思考、工具调用、文件 Diff、命令执行与总结；\n- 当前是 **Demo 后端**（离线、零网络、浏览器端也可用）；\n- 想执行真实任务：桌面端点左下角后端切换为 **OpenCode / Claude Code / Codex**，并用「选择工作区」指向你的仓库。")),
            new(80, new AgentEvent(AgentEventKind.Usage, InputTokens: 3120 + turn * 180, OutputTokens: 428 + turn * 24, CacheRead: 5640 + turn * 320, ReasoningTokens: 96, CostUsd: 0.0124m, Requests: 1)),
        };
        return steps;
    }
}
