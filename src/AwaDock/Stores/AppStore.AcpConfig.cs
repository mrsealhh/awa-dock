using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Stores;

/// <summary>ACP 会话配置（模型 / 思考强度 / 模式）与斜杠命令的共享状态处理。</summary>
public sealed partial class AppStore
{
    public const int MaxSessionCommands = 200;

    static readonly IReadOnlyList<AcpConfigOption> NoConfigOptions = Array.Empty<AcpConfigOption>();
    int _acpConfigSwitching;

    /// <summary>把 Agent 下发的完整配置列表写入会话，并同步顶栏模型显示。</summary>
    void ApplyConfigOptions(ChatSession s, IReadOnlyList<AcpConfigOption> options)
    {
        s.ConfigOptions.Value = options ?? NoConfigOptions;
        string model = AcpProtocol.ModelValueOf(s.ConfigOptions.Value);
        if (model.Length > 0) s.Model.Value = ShortModelName(model);
        ScheduleSaveSessions();
    }

    static IReadOnlyList<AcpConfigOption> PatchConfigOptions(IReadOnlyList<AcpConfigOption> current, string configId, string value)
    {
        if (current.Count == 0) return current;
        var next = new List<AcpConfigOption>(current.Count);
        for (int i = 0; i < current.Count; i++)
        {
            var opt = current[i];
            next.Add(string.Equals(opt.Id, configId, StringComparison.Ordinal) ? opt with { CurrentValue = value } : opt);
        }
        return next;
    }

    static string ConfigValueDisplay(AcpConfigOption? option, string fallbackValue)
    {
        if (option is null) return fallbackValue;
        string current = option.CurrentValue ?? string.Empty;
        for (int i = 0; i < option.Options.Count; i++)
        {
            if (string.Equals(option.Options[i].Value, current, StringComparison.Ordinal))
                return option.Options[i].Name;
        }
        return current.Length > 0 ? current : fallbackValue;
    }

    /// <summary>
    /// 切换当前会话的 ACP 配置项（模型 / 思考强度 / 模式）。
    /// 运行中先等待本轮结束；成功后更新 ConfigOptions 与模型显示，失败通过 Toast 给出原因。
    /// </summary>
    public async Task SetAcpConfigOptionAsync(ChatSession s, string configId, string value)
    {
        if (s is null || string.IsNullOrWhiteSpace(configId)) return;
        var outcome = await SetAcpConfigOptionCoreAsync(s, configId, value).ConfigureAwait(true);
        if (outcome.Message.Length > 0) ShowToast(outcome.Message, outcome.Kind);
    }

    /// <summary>供统一模型配置应用复用：返回切换结果而不直接弹 Toast，便于按顺序应用多项配置。</summary>
    internal async Task<AcpConfigSetOutcome> SetAcpConfigOptionCoreAsync(ChatSession s, string configId, string value)
    {
        if (s is null || string.IsNullOrWhiteSpace(configId)) return new AcpConfigSetOutcome(false, string.Empty, "warn");
        configId = configId.Trim();
        value = value ?? string.Empty;
        if (s.Status.Value == SessionStatus.Running)
            return new AcpConfigSetOutcome(false, "请等待本轮完成后切换配置", "warn");
        if (s.IsSeed || s.IsDemoBackend || !CanRunProcesses || _host is null)
            return new AcpConfigSetOutcome(false, "当前会话不支持 ACP 配置调整", "info");
        if (string.IsNullOrWhiteSpace(s.ExternalSessionId))
            return new AcpConfigSetOutcome(false, "请先发送一条消息建立 ACP 会话后再调整配置", "info");
        if (Interlocked.CompareExchange(ref _acpConfigSwitching, 1, 0) != 0)
            return new AcpConfigSetOutcome(false, "正在切换其它配置项，请稍候", "info");
        try
        {
            string ws = string.IsNullOrWhiteSpace(s.Workspace.Value) ? Workspace.Value : s.Workspace.Value;
            AcpConfigChangeResult result;
            try
            {
                result = await _host.SetAcpConfigOptionAsync(s.BackendId, ws, s.ExternalSessionId, configId, value, CancellationToken.None)
                    .ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                return new AcpConfigSetOutcome(false, "切换配置失败：" + ex.Message, "warn");
            }

            if (!result.Ok)
                return new AcpConfigSetOutcome(false, string.IsNullOrWhiteSpace(result.Message) ? "切换配置失败" : result.Message, "warn");

            var options = result.ConfigOptions is { Count: > 0 }
                ? result.ConfigOptions
                : PatchConfigOptions(s.ConfigOptions.Value, configId, value);
            ApplyConfigOptions(s, options);

            AcpConfigOption? changed = null;
            for (int i = 0; i < options.Count; i++)
            {
                if (string.Equals(options[i].Id, configId, StringComparison.Ordinal)) { changed = options[i]; break; }
            }
            string label = changed is not null && changed.Name.Length > 0 ? changed.Name : configId;
            return new AcpConfigSetOutcome(true, "已切换 " + label + "：" + ConfigValueDisplay(changed, value), "ok");
        }
        finally
        {
            Interlocked.Exchange(ref _acpConfigSwitching, 0);
        }
    }
}

/// <summary>一次 ACP 配置项切换的内部结果（Ok / 提示文案 / Toast 类型）。</summary>
internal readonly record struct AcpConfigSetOutcome(bool Ok, string Message, string Kind);
