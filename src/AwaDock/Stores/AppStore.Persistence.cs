using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Stores;

/// <summary>会话持久化：把会话元数据、条目、用量与外部 ACP 会话 id 存入偏好。</summary>
public sealed partial class AppStore
{
    public const string SessionsPreferenceKey = "awadock.sessions.v1";

    const int SaveDebounceMs = 350;
    const int MaxPersistedItemsPerSession = 60;
    const int MaxPersistText = 16_000;
    const int MaxPersistInput = 4_000;
    const int MaxPersistOutput = 8_000;
    const int MaxPersistDiff = 12_000;
    const int MaxPersistMeta = 512;
    const int MaxPersistSmall = 256;
    const int MaxPersistPrompt = 16_000;

    readonly object _persistLock = new();
    // 记录每个会话在内存条目之前被持久化裁剪掉的历史条目数（重启后用于对齐时间旅行对话边界）。
    readonly Dictionary<string, int> _hiddenItemsBySession = new(StringComparer.Ordinal);
    Timer? _saveTimer;
    volatile bool _restoringSessions;

    /// <summary>会话当前内存条目前面被持久化窗口省略（或内存裁剪）的历史条目数。</summary>
    public int HiddenItemsBefore(ChatSession s)
    {
        if (s is null) return 0;
        lock (_persistLock)
            return _hiddenItemsBySession.TryGetValue(s.Id, out int hidden) ? hidden : 0;
    }

    /// <summary>序列化当前全部会话（测试 / 调试用，不依赖平台 PreferencesStore）。</summary>
    public string? SerializeSessionsForTest()
    {
        lock (_persistLock)
        {
            return SerializeSessionsCore();
        }
    }

    /// <summary>从 JSON 恢复会话并替换当前会话列表；损坏或没有有效会话时返回 false 且保持现有状态。</summary>
    public bool RestoreSessionsFromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;
        PersistedSessionsDoc? doc;
        try
        {
            doc = JsonSerializer.Deserialize(json, SessionPersistenceJsonContext.Default.PersistedSessionsDoc);
        }
        catch
        {
            return false;
        }
        if (doc?.Sessions is null || doc.Sessions.Count == 0) return false;

        int maxSessionSeq = 0;
        int maxItemSeq = 0;
        foreach (var dto in doc.Sessions)
        {
            if (dto is null) continue;
            TrackSeq(dto.Id, 's', ref maxSessionSeq);
            if (dto.Items is null) continue;
            foreach (var item in dto.Items)
                if (item is not null) TrackSeq(item.Id, 'i', ref maxItemSeq);
        }

        int nextItemSeq = maxItemSeq;
        var restored = new List<ChatSession>(doc.Sessions.Count);
        var restoredHidden = new Dictionary<string, int>(StringComparer.Ordinal);
        var restoredInterrupted = new List<ChatSession>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dto in doc.Sessions)
        {
            if (dto is null) continue;
            string id = (dto.Id ?? string.Empty).Trim();
            if (id.Length == 0 || !seen.Add(id)) continue;
            bool isSeed = dto.IsSeed && IsKnownDemoSeedId(id);
            // 真实桌面宿主升级后清理历史残留的演示会话，避免旧演示数据继续出现在新产品工作台。
            if (_host is not DemoHostServices && (dto.IsSeed || isSeed || IsKnownDemoSeedId(id) && string.Equals(dto.Workspace, LegacyDemoWorkspace, StringComparison.OrdinalIgnoreCase)))
                continue;
            bool wasRunning = dto.Status == (int)SessionStatus.Running;
            var restoredSession = BuildRestoredSession(dto, id, isSeed, ref nextItemSeq);
            restored.Add(restoredSession);
            if (wasRunning) restoredInterrupted.Add(restoredSession);
            int hidden = Math.Max(0, dto.HiddenItemCount);
            if (hidden > 0) restoredHidden[id] = hidden;
        }
        if (restored.Count == 0) return false;

        lock (_persistLock)
        {
            _restoringSessions = true;
            _hiddenItemsBySession.Clear();
            foreach (var kv in restoredHidden) _hiddenItemsBySession[kv.Key] = kv.Value;
        }
        try
        {
            Sessions.Value = restored;
            EnsureSeq(ref _sessionSeq, maxSessionSeq);
            EnsureSeq(ref _itemSeq, nextItemSeq);
            if (Session(ActiveChatId.Value) is null)
                ActiveChatId.Value = restored[0].Id;
        }
        finally
        {
            lock (_persistLock) { _restoringSessions = false; }
        }
        // 仅把“运行中 → 已中断”的恢复结果尽快落盘，避免再次启动重复追加中断说明。
        if (restoredInterrupted.Count > 0)
        {
            foreach (var interrupted in restoredInterrupted)
                LogRecoveryEvent(LogLevel.Warn, "session.interrupted", interrupted, "reason=restored-running");
            ScheduleSaveSessions();
        }
        return true;
    }

    /// <summary>请求一次防抖保存：350ms 内的连续变更合并为一次写入。</summary>
    public void ScheduleSaveSessions()
    {
        lock (_persistLock)
        {
            if (_prefs is null || _disposed || _restoringSessions) return;
            _saveTimer ??= new Timer(OnSaveTimer, null, Timeout.Infinite, Timeout.Infinite);
            _saveTimer.Change(SaveDebounceMs, Timeout.Infinite);
        }
    }

    /// <summary>立即把当前会话写入偏好并 flush（用于退出 / 测试）。</summary>
    public void FlushSessions()
    {
        lock (_persistLock)
        {
            FlushSessionsLocked();
        }
        // 落盘完成后再裁剪休眠会话内存，避免在持久化锁内做 State 更新或递归保存。
        AutoTrimDormantSessionMemory();
    }

    void FlushPersistenceAndMarkDisposed()
    {
        lock (_persistLock)
        {
            if (_disposed) return;
            FlushSessionsLocked();
            _disposed = true;
        }
    }

    void FlushSessionsLocked()
    {
        if (_saveTimer is not null)
        {
            try { _saveTimer.Dispose(); } catch { }
            _saveTimer = null;
        }
        if (_prefs is null || _disposed || _restoringSessions) return;
        SaveSessionsLocked();
    }

    void OnSaveTimer(object? state)
    {
        bool saved = false;
        lock (_persistLock)
        {
            if (_prefs is null || _disposed || _restoringSessions) return;
            SaveSessionsLocked();
            saved = true;
        }
        if (saved) AutoTrimDormantSessionMemory();
    }

    void SaveSessionsLocked()
    {
        if (_prefs is null) return;
        try
        {
            string json = SerializeSessionsCore();
            _prefs.SetString(SessionsPreferenceKey, json);
            _prefs.Flush();
        }
        catch
        {
            // 偏好写入失败不影响当前会话
        }
    }

    string SerializeSessionsCore()
    {
        var sessions = Sessions.Value;
        var doc = new PersistedSessionsDoc
        {
            Version = 1,
            Sessions = new List<PersistedSessionDto>(sessions.Count),
        };
        foreach (var s in sessions)
        {
            if (s is null || string.IsNullOrEmpty(s.Id)) continue;
            doc.Sessions.Add(ToDto(s));
        }
        return JsonSerializer.Serialize(doc, SessionPersistenceJsonContext.Default.PersistedSessionsDoc);
    }

    PersistedSessionDto ToDto(ChatSession s)
    {
        var items = s.Items.Value;
        int skip = Math.Max(0, items.Count - MaxPersistedItemsPerSession);
        int hiddenBefore = _hiddenItemsBySession.TryGetValue(s.Id, out int priorHidden) ? Math.Max(0, priorHidden) : 0;
        var storedItems = new List<PersistedItemDto>(Math.Min(items.Count, MaxPersistedItemsPerSession));
        for (int i = skip; i < items.Count; i++)
        {
            var it = items[i];
            if (it is null) continue;
            storedItems.Add(new PersistedItemDto
            {
                Id = Trim(it.Id, MaxPersistSmall),
                Kind = (int)it.Kind,
                Text = Trim(it.Text, MaxPersistText),
                Tool = Trim(it.Tool, MaxPersistSmall),
                ToolTitle = Trim(it.ToolTitle, MaxPersistMeta),
                Input = Trim(it.Input, MaxPersistInput),
                Output = Trim(it.Output, MaxPersistOutput),
                Diff = Trim(it.Diff, MaxPersistDiff),
                Status = (int)it.Status,
                Added = it.Added,
                Removed = it.Removed,
                DurationMs = it.DurationMs,
                CallId = Trim(it.CallId, MaxPersistSmall),
                Meta = Trim(it.Meta, MaxPersistMeta),
                Language = Trim(it.Language, MaxPersistSmall),
                TokensIn = it.TokensIn,
                TokensOut = it.TokensOut,
            });
        }
        var usage = s.Usage.Value;
        return new PersistedSessionDto
        {
            Id = s.Id,
            Accent = s.Accent,
            BackendId = s.BackendId,
            IsSeed = s.IsSeed,
            Title = s.Title.Value,
            BackendLabel = s.BackendLabel.Value,
            Model = s.Model.Value,
            Status = (int)s.Status.Value,
            Archived = s.Archived.Value,
            Items = storedItems,
            Usage = new PersistedUsageDto
            {
                InputTokens = usage.InputTokens,
                OutputTokens = usage.OutputTokens,
                CacheRead = usage.CacheRead,
                CacheWrite = usage.CacheWrite,
                ReasoningTokens = usage.ReasoningTokens,
                CostUsd = usage.CostUsd,
                DurationMs = usage.DurationMs,
                Requests = usage.Requests,
            },
            Workspace = s.Workspace.Value,
            Branch = s.Branch.Value,
            CreatedLabel = s.CreatedLabel.Value,
            ExternalSessionId = s.ExternalSessionId,
            Turn = s.Turn,
            HiddenItemCount = (int)Math.Min(int.MaxValue, (long)hiddenBefore + skip),
            ConfigOptions = ToConfigOptionDtos(s.ConfigOptions.Value),
            LastPrompt = Trim(s.LastPrompt, MaxPersistPrompt),
            Interrupted = s.Interrupted.Value,
            RecoveryNotice = Trim(s.RecoveryNotice.Value, 512),
            Connection = (int)s.Connection.Value,
        };
    }

    static List<PersistedConfigOptionDto>? ToConfigOptionDtos(IReadOnlyList<AcpConfigOption> options)
    {
        if (options.Count == 0) return null;
        var list = new List<PersistedConfigOptionDto>(options.Count);
        for (int i = 0; i < options.Count; i++)
        {
            var opt = options[i];
            if (opt is null || string.IsNullOrEmpty(opt.Id)) continue;
            var values = new List<PersistedConfigOptionValueDto>(opt.Options.Count);
            for (int j = 0; j < opt.Options.Count; j++)
            {
                var v = opt.Options[j];
                if (v is null || string.IsNullOrEmpty(v.Value)) continue;
                values.Add(new PersistedConfigOptionValueDto
                {
                    Value = Trim(v.Value, MaxPersistSmall),
                    Name = Trim(v.Name, MaxPersistSmall),
                    Description = Trim(v.Description, MaxPersistMeta),
                });
            }
            list.Add(new PersistedConfigOptionDto
            {
                Id = Trim(opt.Id, MaxPersistSmall),
                Name = Trim(opt.Name, MaxPersistSmall),
                Category = Trim(opt.Category, MaxPersistSmall),
                Type = Trim(opt.Type, MaxPersistSmall),
                CurrentValue = Trim(opt.CurrentValue, MaxPersistSmall),
                Options = values,
            });
        }
        return list.Count == 0 ? null : list;
    }

    static IReadOnlyList<AcpConfigOption> FromConfigOptionDtos(List<PersistedConfigOptionDto>? options)
    {
        if (options is null || options.Count == 0) return Array.Empty<AcpConfigOption>();
        var list = new List<AcpConfigOption>(options.Count);
        foreach (var dto in options)
        {
            if (dto is null || string.IsNullOrWhiteSpace(dto.Id)) continue;
            var values = new List<AcpConfigOptionValue>();
            if (dto.Options is not null)
            {
                foreach (var v in dto.Options)
                {
                    if (v is null || string.IsNullOrWhiteSpace(v.Value)) continue;
                    values.Add(new AcpConfigOptionValue(v.Value!, v.Name ?? v.Value!, v.Description ?? string.Empty));
                }
            }
            list.Add(new AcpConfigOption(
                dto.Id!,
                string.IsNullOrWhiteSpace(dto.Name) ? dto.Id! : dto.Name!,
                dto.Category ?? string.Empty,
                string.IsNullOrWhiteSpace(dto.Type) ? "select" : dto.Type!,
                dto.CurrentValue ?? string.Empty,
                values));
        }
        return list;
    }

    ChatSession BuildRestoredSession(PersistedSessionDto dto, string id, bool isSeed, ref int itemSeq)
    {
        var s = new ChatSession
        {
            Id = id,
            Accent = string.IsNullOrWhiteSpace(dto.Accent) ? "blue" : dto.Accent!,
            BackendId = string.IsNullOrWhiteSpace(dto.BackendId) ? AgentEventParser.BackendDemo : dto.BackendId!,
            IsSeed = isSeed,
        };
        s.Title.Value = string.IsNullOrWhiteSpace(dto.Title) ? "新会话" : dto.Title!;
        s.BackendLabel.Value = string.IsNullOrWhiteSpace(dto.BackendLabel) ? "Demo" : dto.BackendLabel!;
        s.Model.Value = string.IsNullOrWhiteSpace(dto.Model) ? "离线脚本" : dto.Model!;
        s.Archived.Value = dto.Archived;

        SessionStatus status = dto.Status >= (int)SessionStatus.Idle && dto.Status <= (int)SessionStatus.Error
            ? (SessionStatus)dto.Status
            : SessionStatus.Idle;
        // 进程已重启：上次运行中的会话不再有活的 CLI 进程，转为 Idle 并标记中断。
        bool wasRunning = status == SessionStatus.Running;
        if (wasRunning) status = SessionStatus.Idle;
        s.Status.Value = status;
        s.LastPrompt = dto.LastPrompt ?? string.Empty;

        SessionConnectionState connection = SessionConnectionState.Disconnected;
        if (dto.Connection is int connValue && connValue >= (int)SessionConnectionState.Disconnected && connValue <= (int)SessionConnectionState.Error)
            connection = (SessionConnectionState)connValue;
        if (wasRunning || connection == SessionConnectionState.Connecting)
            connection = SessionConnectionState.Disconnected;
        s.Connection.Value = connection;

        bool interrupted = wasRunning || dto.Interrupted;
        s.Interrupted.Value = interrupted;
        string recoveryNotice = (dto.RecoveryNotice ?? string.Empty).Trim();
        if (wasRunning)
            s.RecoveryNotice.Value = Localization.T("chat.recovery.restored", EffectiveRestoreLanguage());
        else if (interrupted && recoveryNotice.Length == 0)
            s.RecoveryNotice.Value = Localization.T("chat.recovery.unknown", EffectiveRestoreLanguage());
        else
            s.RecoveryNotice.Value = recoveryNotice;

        var items = new List<ChatItem>();
        if (dto.Items is not null)
        {
            foreach (var it in dto.Items)
            {
                var restored = ToItem(it, ref itemSeq);
                if (restored is not null) items.Add(restored);
            }
        }
        if (wasRunning)
        {
            string noticeId = "i" + (++itemSeq).ToString(CultureInfo.InvariantCulture);
            items.Add(ChatItem.Notice(noticeId, Localization.T("chat.recovery.restored.notice", EffectiveRestoreLanguage())));
        }
        s.Items.Value = items;

        var u = dto.Usage;
        s.Usage.Value = u is null
            ? default
            : new SessionUsage(u.InputTokens, u.OutputTokens, u.CacheRead, u.CacheWrite,
                u.ReasoningTokens, u.CostUsd, u.DurationMs, u.Requests);

        s.Workspace.Value = dto.Workspace ?? string.Empty;
        s.Branch.Value = dto.Branch ?? string.Empty;
        s.CreatedLabel.Value = string.IsNullOrWhiteSpace(dto.CreatedLabel) ? "刚刚" : dto.CreatedLabel!;
        s.ExternalSessionId = dto.ExternalSessionId ?? string.Empty;
        s.Turn = Math.Max(0, dto.Turn);
        s.ConfigOptions.Value = FromConfigOptionDtos(dto.ConfigOptions);
        s.Cts = null;
        return s;
    }

    string EffectiveRestoreLanguage()
    {
        try
        {
            if (_prefs is not null)
                return Localization.Normalize(_prefs.GetString(LanguagePreferenceKey, Localization.DefaultLanguage));
        }
        catch
        {
            // ignore preference read failure
        }
        return Language.Value;
    }

    static ChatItem? ToItem(PersistedItemDto? dto, ref int itemSeq)
    {
        if (dto is null) return null;
        string id = string.IsNullOrWhiteSpace(dto.Id)
            ? "i" + (++itemSeq).ToString(CultureInfo.InvariantCulture)
            : dto.Id!;
        ItemKind kind = dto.Kind >= (int)ItemKind.User && dto.Kind <= (int)ItemKind.Error
            ? (ItemKind)dto.Kind
            : ItemKind.Notice;
        ToolState status = dto.Status >= (int)ToolState.Running && dto.Status <= (int)ToolState.Failed
            ? (ToolState)dto.Status
            : ToolState.Done;
        return new ChatItem(
            id, kind,
            Text: dto.Text ?? string.Empty,
            Tool: dto.Tool ?? string.Empty,
            ToolTitle: dto.ToolTitle ?? string.Empty,
            Input: dto.Input ?? string.Empty,
            Output: dto.Output ?? string.Empty,
            Diff: dto.Diff ?? string.Empty,
            Status: status,
            Added: dto.Added,
            Removed: dto.Removed,
            DurationMs: dto.DurationMs,
            CallId: dto.CallId ?? string.Empty,
            Meta: dto.Meta ?? string.Empty,
            Language: dto.Language ?? string.Empty,
            TokensIn: dto.TokensIn,
            TokensOut: dto.TokensOut);
    }

    static string Trim(string? text, int max)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (text.Length <= max) return text;
        int cut = max;
        if (cut > 0 && char.IsHighSurrogate(text[cut - 1])) cut--;
        return text[..cut] + "…";
    }

    static bool IsKnownDemoSeedId(string id)
    {
        foreach (var seed in DemoCatalog.Sessions)
        {
            if (string.Equals(seed.Id, id, StringComparison.Ordinal)) return true;
        }
        return false;
    }

    static void TrackSeq(string? id, char prefix, ref int max)
    {
        if (string.IsNullOrEmpty(id) || id.Length <= 1 || id[0] != prefix) return;
        if (int.TryParse(id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int n) &&
            n > 0 && n < int.MaxValue && n > max)
            max = n;
    }

    static void EnsureSeq(ref int seq, int min)
    {
        int cur = Volatile.Read(ref seq);
        while (min > cur)
        {
            int prev = Interlocked.CompareExchange(ref seq, min, cur);
            if (prev == cur) break;
            cur = prev;
        }
    }
}

sealed class PersistedSessionsDoc
{
    public int Version { get; set; } = 1;
    public List<PersistedSessionDto> Sessions { get; set; } = new();
}

sealed class PersistedSessionDto
{
    public string? Id { get; set; }
    public string? Accent { get; set; }
    public string? BackendId { get; set; }
    public bool IsSeed { get; set; }
    public string? Title { get; set; }
    public string? BackendLabel { get; set; }
    public string? Model { get; set; }
    public int Status { get; set; }
    public bool Archived { get; set; }
    public List<PersistedItemDto>? Items { get; set; }
    public PersistedUsageDto? Usage { get; set; }
    public string? Workspace { get; set; }
    public string? Branch { get; set; }
    public string? CreatedLabel { get; set; }
    public string? ExternalSessionId { get; set; }
    public int Turn { get; set; }
    public int HiddenItemCount { get; set; }
    public List<PersistedConfigOptionDto>? ConfigOptions { get; set; }
    public string? LastPrompt { get; set; }
    public bool Interrupted { get; set; }
    public string? RecoveryNotice { get; set; }
    public int? Connection { get; set; }
}

sealed class PersistedConfigOptionDto
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Category { get; set; }
    public string? Type { get; set; }
    public string? CurrentValue { get; set; }
    public List<PersistedConfigOptionValueDto>? Options { get; set; }
}

sealed class PersistedConfigOptionValueDto
{
    public string? Value { get; set; }
    public string? Name { get; set; }
    public string? Description { get; set; }
}

sealed class PersistedItemDto
{
    public string? Id { get; set; }
    public int Kind { get; set; }
    public string? Text { get; set; }
    public string? Tool { get; set; }
    public string? ToolTitle { get; set; }
    public string? Input { get; set; }
    public string? Output { get; set; }
    public string? Diff { get; set; }
    public int Status { get; set; }
    public int Added { get; set; }
    public int Removed { get; set; }
    public long DurationMs { get; set; }
    public string? CallId { get; set; }
    public string? Meta { get; set; }
    public string? Language { get; set; }
    public long TokensIn { get; set; }
    public long TokensOut { get; set; }
}

sealed class PersistedUsageDto
{
    public long InputTokens { get; set; }
    public long OutputTokens { get; set; }
    public long CacheRead { get; set; }
    public long CacheWrite { get; set; }
    public long ReasoningTokens { get; set; }
    public decimal CostUsd { get; set; }
    public double DurationMs { get; set; }
    public int Requests { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false)]
[JsonSerializable(typeof(PersistedSessionsDoc))]
internal sealed partial class SessionPersistenceJsonContext : JsonSerializerContext
{
}
