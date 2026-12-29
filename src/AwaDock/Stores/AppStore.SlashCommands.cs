using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading.Tasks;
using AwaDock.Core;

namespace AwaDock.Stores;

/// <summary>
/// 本地斜杠命令执行：在发送给 Agent 之前拦截内置命令（/model /mode /thinking /session /new /stop /help），
/// 结果以本地 Notice 追加到当前会话，不走用户气泡、不改标题、不调用 RunAgentAsync。
/// </summary>
public sealed partial class AppStore
{
    /// <summary>尝试把输入作为本地斜杠命令执行；非本地命令返回 false。</summary>
    public bool TryHandleLocalSlashCommand(ChatSession s, string raw)
    {
        var parsed = SlashCommands.Parse(raw);
        if (!parsed.IsLocal) return false;
        _ = ExecuteLocalSlashCommandAsync(s, parsed);
        return true;
    }

    /// <summary>供测试与内部调用：执行一条本地斜杠命令（非本地命令为空操作）。</summary>
    public Task ExecuteLocalSlashCommandAsync(ChatSession s, string raw)
    {
        var parsed = SlashCommands.Parse(raw);
        return parsed.IsLocal ? ExecuteLocalSlashCommandAsync(s, parsed) : Task.CompletedTask;
    }

    public async Task ExecuteLocalSlashCommandAsync(ChatSession s, SlashCommandParseResult parsed)
    {
        if (s is null || parsed is null || parsed.Definition is null) return;
        var def = parsed.Definition;
        try
        {
            if (s.Status.Value == SessionStatus.Running && !def.AllowWhileRunning)
            {
                AppendSlashNotice(s, FormatT("slash.running.blocked", def.Name));
                return;
            }
            switch (def.Name)
            {
                case "model":
                    await ExecuteConfigSlashAsync(s, parsed, AcpConfigOptionKind.Model).ConfigureAwait(true);
                    break;
                case "mode":
                    await ExecuteConfigSlashAsync(s, parsed, AcpConfigOptionKind.Mode).ConfigureAwait(true);
                    break;
                case "thinking":
                    await ExecuteConfigSlashAsync(s, parsed, AcpConfigOptionKind.Thinking).ConfigureAwait(true);
                    break;
                case "session":
                    ExecuteSessionSlash(s, parsed);
                    break;
                case "new":
                    AppendSlashNotice(s, T("slash.new.created"));
                    NewSession();
                    break;
                case "stop":
                    ExecuteStopSlash(s);
                    break;
                case "retry":
                    if (await RetryLastTurnAsync(s).ConfigureAwait(true))
                        AppendSlashNotice(s, T("slash.retry.started"));
                    else
                        AppendSlashNotice(s, T("slash.retry.failed"));
                    break;
                case "reconnect":
                    if (!await ReconnectSessionAsync(s).ConfigureAwait(true))
                        AppendSlashNotice(s, T("slash.reconnect.failed"));
                    break;
                case "help":
                    AppendSlashNotice(s, BuildHelpText());
                    break;
            }
        }
        catch (Exception ex)
        {
            AppendSlashNotice(s, FormatT("slash.exception", ex.Message));
        }
    }

    void AppendSlashNotice(ChatSession s, string text)
    {
        if (s is null || string.IsNullOrWhiteSpace(text)) return;
        s.Items.Update(list => AppendItem(list, ChatItem.Notice(NewItemId(), text)));
    }

    // ---------------------------------------------------------------- /model /mode /thinking

    async Task ExecuteConfigSlashAsync(ChatSession s, SlashCommandParseResult parsed, AcpConfigOptionKind kind)
    {
        var options = s.ConfigOptions.Value;
        var option = SlashConfigOptions.Find(options, kind);
        if (option is null)
        {
            AppendSlashNotice(s, MissingConfigText(options, kind));
            return;
        }

        string query = parsed.Arguments.Trim();
        if (query.Length == 0)
        {
            AppendSlashNotice(s, BuildConfigListText(kind, option));
            return;
        }

        var match = SlashConfigOptions.MatchValue(option.Options, query);
        switch (match.Status)
        {
            case OptionMatchStatus.Matched:
                await ApplyConfigMatchAsync(s, kind, option, match.Value!).ConfigureAwait(true);
                break;
            case OptionMatchStatus.Ambiguous:
                AppendSlashNotice(s, BuildAmbiguousText(kind, option, query, match.Candidates));
                break;
            case OptionMatchStatus.NotFound:
                AppendSlashNotice(s, BuildNotFoundText(kind, option, query));
                break;
            default:
                AppendSlashNotice(s, BuildConfigListText(kind, option));
                break;
        }
    }

    async Task ApplyConfigMatchAsync(ChatSession s, AcpConfigOptionKind kind, AcpConfigOption option, AcpConfigOptionValue chosen)
    {
        string label = ConfigKindLabel(kind);
        string display = OptionValueLabel(chosen);
        if (string.Equals(option.CurrentValue, chosen.Value, StringComparison.OrdinalIgnoreCase))
        {
            AppendSlashNotice(s, FormatT("slash.config.already", label, display));
            return;
        }
        if (s.IsSeed || s.IsDemoBackend || !CanRunProcesses || _host is null)
        {
            AppendSlashNotice(s, T("slash.config.unsupported"));
            return;
        }
        if (string.IsNullOrWhiteSpace(s.ExternalSessionId))
        {
            AppendSlashNotice(s, T("slash.config.no.session"));
            return;
        }
        var outcome = await SetAcpConfigOptionCoreAsync(s, option.Id, chosen.Value).ConfigureAwait(true);
        if (outcome.Ok)
        {
            var updated = FindOptionById(s.ConfigOptions.Value, option.Id);
            if (updated is not null)
            {
                string current = ConfigValueDisplay(updated, chosen.Value);
                if (!string.IsNullOrWhiteSpace(current)) display = current;
            }
            string message = FormatT("slash.config.switched", label, display);
            AppendSlashNotice(s, message);
            ShowToast(message, "ok");
            return;
        }
        string reason = string.IsNullOrWhiteSpace(outcome.Message) ? T("slash.config.failed") : outcome.Message;
        AppendSlashNotice(s, reason);
        ShowToast(reason, outcome.Kind.Length > 0 ? outcome.Kind : "warn");
    }

    static AcpConfigOption? FindOptionById(IReadOnlyList<AcpConfigOption> options, string id)
    {
        for (int i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i].Id, id, StringComparison.Ordinal)) return options[i];
        }
        return null;
    }

    string MissingConfigText(IReadOnlyList<AcpConfigOption> options, AcpConfigOptionKind kind)
    {
        bool empty = options is null || options.Count == 0;
        return kind switch
        {
            AcpConfigOptionKind.Model => T(empty ? "slash.model.no.options" : "slash.model.no.option"),
            AcpConfigOptionKind.Mode => T(empty ? "slash.mode.no.options" : "slash.mode.no.option"),
            _ => T(empty ? "slash.thinking.no.options" : "slash.thinking.no.option"),
        };
    }

    string ConfigKindLabel(AcpConfigOptionKind kind) => kind switch
    {
        AcpConfigOptionKind.Model => T("slash.kind.model"),
        AcpConfigOptionKind.Mode => T("slash.kind.mode"),
        _ => T("slash.kind.thinking"),
    };

    string ConfigListTitle(AcpConfigOptionKind kind) => kind switch
    {
        AcpConfigOptionKind.Model => T("slash.list.model"),
        AcpConfigOptionKind.Mode => T("slash.list.mode"),
        _ => T("slash.list.thinking"),
    };

    static string ConfigCommandName(AcpConfigOptionKind kind) => kind switch
    {
        AcpConfigOptionKind.Model => "model",
        AcpConfigOptionKind.Mode => "mode",
        _ => "thinking",
    };

    static string OptionValueLabel(AcpConfigOptionValue value)
    {
        string v = value.Value ?? string.Empty;
        string n = value.Name ?? string.Empty;
        if (n.Length == 0 || string.Equals(n, v, StringComparison.Ordinal)) return v;
        return n + " — " + v;
    }

    string FormatOptionLine(AcpConfigOption option, int index, AcpConfigOptionValue value)
    {
        bool current = string.Equals(value.Value, option.CurrentValue, StringComparison.OrdinalIgnoreCase);
        string marker = current ? "✓ " : "  ";
        string suffix = current ? T("slash.config.current") : string.Empty;
        return marker + index.ToString(CultureInfo.InvariantCulture) + ". " + OptionValueLabel(value) + suffix;
    }

    int OptionIndex(AcpConfigOption option, AcpConfigOptionValue value)
    {
        for (int i = 0; i < option.Options.Count; i++)
        {
            if (ReferenceEquals(option.Options[i], value)) return i;
            if (string.Equals(option.Options[i].Value, value.Value, StringComparison.Ordinal)) return i;
        }
        return -1;
    }

    string BuildConfigListText(AcpConfigOptionKind kind, AcpConfigOption option)
    {
        var sb = new StringBuilder();
        sb.Append(FormatT("slash.config.list.title", ConfigListTitle(kind), option.Options.Count));
        for (int i = 0; i < option.Options.Count; i++)
            sb.Append('\n').Append(FormatOptionLine(option, i + 1, option.Options[i]));
        string usage = "/" + ConfigCommandName(kind) + " " + T("slash.cmd." + ConfigCommandName(kind) + ".args");
        sb.Append('\n').Append(FormatT("slash.common.usage", usage));
        return sb.ToString();
    }

    string BuildAmbiguousText(AcpConfigOptionKind kind, AcpConfigOption option, string query, IReadOnlyList<AcpConfigOptionValue> candidates)
    {
        var sb = new StringBuilder();
        sb.Append(FormatT("slash.config.ambiguous", query));
        for (int i = 0; i < candidates.Count; i++)
        {
            int idx = OptionIndex(option, candidates[i]);
            sb.Append('\n').Append(FormatOptionLine(option, idx >= 0 ? idx + 1 : i + 1, candidates[i]));
        }
        return sb.ToString();
    }

    string BuildNotFoundText(AcpConfigOptionKind kind, AcpConfigOption option, string query)
    {
        var sb = new StringBuilder();
        sb.Append(FormatT("slash.config.notfound", query));
        for (int i = 0; i < option.Options.Count; i++)
            sb.Append('\n').Append(FormatOptionLine(option, i + 1, option.Options[i]));
        string usage = "/" + ConfigCommandName(kind) + " " + T("slash.cmd." + ConfigCommandName(kind) + ".args");
        sb.Append('\n').Append(FormatT("slash.common.usage", usage));
        return sb.ToString();
    }

    // ---------------------------------------------------------------- /session

    void ExecuteSessionSlash(ChatSession s, SlashCommandParseResult parsed)
    {
        string args = parsed.Arguments.Trim();
        string sub = args;
        string rest = string.Empty;
        int sp = -1;
        for (int i = 0; i < args.Length; i++)
        {
            if (char.IsWhiteSpace(args[i])) { sp = i; break; }
        }
        if (sp == 0)
        {
            sub = string.Empty;
            rest = args.Trim();
        }
        else if (sp > 0)
        {
            sub = args[..sp];
            rest = args[(sp + 1)..].Trim();
        }

        switch (sub.ToLowerInvariant())
        {
            case "":
            case "info":
                AppendSlashNotice(s, BuildSessionInfoText(s));
                break;
            case "rename":
                if (rest.Length == 0)
                {
                    AppendSlashNotice(s, T("slash.session.rename.usage"));
                    break;
                }
                if (RenameSession(s.Id, rest))
                    AppendSlashNotice(s, FormatT("slash.session.renamed", s.Title.Value));
                else
                    AppendSlashNotice(s, T("slash.session.rename.failed"));
                break;
            case "archive":
                if (s.Status.Value == SessionStatus.Running)
                {
                    AppendSlashNotice(s, T("slash.session.archive.running"));
                    break;
                }
                if (s.Archived.Value)
                {
                    AppendSlashNotice(s, T("slash.session.archive.already"));
                    break;
                }
                if (ArchiveSession(s.Id))
                    AppendSlashNotice(s, T("slash.session.archived"));
                else
                    AppendSlashNotice(s, T("slash.session.archive.failed"));
                break;
            case "export":
                OpenExportDialog(s.Id);
                AppendSlashNotice(s, T("slash.session.export.opened"));
                break;
            default:
                AppendSlashNotice(s, T("slash.session.usage"));
                break;
        }
    }

    string BuildSessionInfoText(ChatSession s)
    {
        string status = s.Status.Value switch
        {
            SessionStatus.Running => T("chat.status.running"),
            SessionStatus.Error => T("chat.status.error"),
            SessionStatus.Idle => T("chat.status.idle"),
            _ => T("chat.status.done"),
        };
        string workspace = string.IsNullOrWhiteSpace(s.Workspace.Value) ? T("chat.ws.none") : s.Workspace.Value;
        var sb = new StringBuilder();
        sb.Append(T("slash.session.header"));
        sb.Append('\n').Append(FormatT("slash.session.title", s.Title.Value));
        sb.Append('\n').Append(FormatT("slash.session.backend", s.BackendLabel.Value));
        sb.Append('\n').Append(FormatT("slash.session.model", s.Model.Value));
        sb.Append('\n').Append(FormatT("slash.session.status", status));
        sb.Append('\n').Append(FormatT("slash.session.external", TruncateExternalId(s.ExternalSessionId)));
        sb.Append('\n').Append(FormatT("slash.session.workspace", workspace));
        return sb.ToString();
    }

    string TruncateExternalId(string? id)
    {
        string v = (id ?? string.Empty).Trim();
        if (v.Length == 0) return T("slash.session.external.none");
        if (v.Length <= 16) return v;
        return v[..8] + "…" + v[^4..];
    }

    // ---------------------------------------------------------------- /stop /help

    void ExecuteStopSlash(ChatSession s)
    {
        if (s.Status.Value != SessionStatus.Running)
        {
            AppendSlashNotice(s, T("slash.stop.idle"));
            return;
        }
        Stop(s);
        AppendSlashNotice(s, T("slash.stop.stopped"));
    }

    string BuildHelpText()
    {
        var sb = new StringBuilder();
        sb.Append(T("slash.help.title"));
        foreach (var def in SlashCommands.All)
        {
            string usage = def.ArgsHint.Length > 0
                ? "/" + def.Name + " " + T(def.ArgsKey)
                : "/" + def.Name;
            sb.Append('\n').Append(FormatT("slash.help.line", usage, T(def.SummaryKey)));
        }
        sb.Append('\n').Append(T("slash.help.footer"));
        return sb.ToString();
    }
}
