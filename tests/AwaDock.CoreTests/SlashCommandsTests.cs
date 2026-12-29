using System;
using System.Collections.Generic;
using System.Linq;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class SlashCommandsTests
{
    static IReadOnlyList<AcpConfigOption> SampleOptions() =>
    [
        new AcpConfigOption("model", "Model", "model", "select", "deepseek/deepseek-v4-pro",
        [
            new AcpConfigOptionValue("deepseek/deepseek-v4-pro", "DeepSeek / DeepSeek V4 Pro"),
            new AcpConfigOptionValue("deepseek/deepseek-flash", "DeepSeek / DeepSeek V4.1 Flash"),
            new AcpConfigOptionValue("anthropic/claude-sonnet-4", "Claude Sonnet 4"),
        ]),
        new AcpConfigOption("effort", "Effort", "thought_level", "select", "default",
        [
            new AcpConfigOptionValue("low", "Low"),
            new AcpConfigOptionValue("high", "High"),
            new AcpConfigOptionValue("default", "Default"),
        ]),
        new AcpConfigOption("mode", "Session Mode", "mode", "select", "build",
        [
            new AcpConfigOptionValue("build", "Build", "The default agent."),
            new AcpConfigOptionValue("plan", "Plan", "Read-only planning."),
        ]),
    ];

    static readonly IReadOnlyList<AcpConfigOptionValue> Efforts =
    [
        new AcpConfigOptionValue("low", "Low"),
        new AcpConfigOptionValue("high", "High"),
        new AcpConfigOptionValue("default", "Default"),
    ];

    [Fact]
    public void Parse_EmptySlashAndPlainTextAndUrls_AreNotCommands()
    {
        Assert.False(SlashCommands.Parse("/").IsSlashCommand);
        Assert.False(SlashCommands.Parse("/   ").IsSlashCommand);
        Assert.False(SlashCommands.Parse("").IsSlashCommand);
        Assert.False(SlashCommands.Parse((string?)null).IsSlashCommand);
        Assert.False(SlashCommands.Parse(" /model").IsSlashCommand);
        Assert.False(SlashCommands.Parse("hello /model").IsSlashCommand);
        Assert.False(SlashCommands.Parse("https://example.com/model").IsSlashCommand);
        Assert.False(SlashCommands.Parse("/path/to/file").IsSlashCommand);
        Assert.False(SlashCommands.Parse("//model").IsSlashCommand);
        Assert.False(SlashCommands.Parse("see /help").IsSlashCommand);
    }

    [Fact]
    public void Parse_KnownCommands_AreCaseInsensitive_AndKeepRawArguments()
    {
        var p = SlashCommands.Parse("/MODEL 2");
        Assert.True(p.IsSlashCommand);
        Assert.True(p.IsLocal);
        Assert.Equal("model", p.Name);
        Assert.Equal("2", p.Arguments);
        Assert.Equal("model", p.Definition!.Name);

        var rename = SlashCommands.Parse("/Session   rename   My   Topic ");
        Assert.True(rename.IsLocal);
        Assert.Equal("session", rename.Name);
        Assert.Equal("rename   My   Topic", rename.Arguments);
        Assert.Equal("session", rename.Definition!.Name);
    }

    [Fact]
    public void Parse_UnknownSlash_IsSlashCommandButNotLocal()
    {
        var p = SlashCommands.Parse("/foo bar baz");
        Assert.True(p.IsSlashCommand);
        Assert.False(p.IsLocal);
        Assert.Null(p.Definition);
        Assert.Equal("foo", p.Name);
        Assert.Equal("bar baz", p.Arguments);
    }

    [Fact]
    public void Catalog_ContainsAllBuiltIns_WithLocalizedKeysAndRunningRules()
    {
        var names = SlashCommands.All.Select(d => d.Name).ToArray();
        Assert.Equal(["model", "mode", "thinking", "session", "new", "stop", "retry", "reconnect", "help"], names);
        Assert.Contains("retry", names);
        Assert.Contains("reconnect", names);

        foreach (var def in SlashCommands.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(def.SummaryKey));
            Assert.True(Localization.HasKey(def.SummaryKey, Localization.ZhCn), $"missing zh key {def.SummaryKey}");
            Assert.True(Localization.HasKey(def.SummaryKey, Localization.EnUs), $"missing en key {def.SummaryKey}");
            if (def.ArgsHint.Length > 0)
            {
                Assert.True(Localization.HasKey(def.ArgsKey, Localization.ZhCn), $"missing zh key {def.ArgsKey}");
                Assert.True(Localization.HasKey(def.ArgsKey, Localization.EnUs), $"missing en key {def.ArgsKey}");
            }
            Assert.NotEmpty(def.Keywords);
            Assert.Equal(def.Name, SlashCommands.Find(def.Name.ToUpperInvariant())!.Name);
        }

        Assert.False(SlashCommands.Find("model")!.AllowWhileRunning);
        Assert.False(SlashCommands.Find("mode")!.AllowWhileRunning);
        Assert.False(SlashCommands.Find("thinking")!.AllowWhileRunning);
        Assert.True(SlashCommands.Find("session")!.AllowWhileRunning);
        Assert.True(SlashCommands.Find("new")!.AllowWhileRunning);
        Assert.True(SlashCommands.Find("stop")!.AllowWhileRunning);
        Assert.False(SlashCommands.Find("retry")!.AllowWhileRunning);
        Assert.False(SlashCommands.Find("reconnect")!.AllowWhileRunning);
        Assert.True(SlashCommands.Find("help")!.AllowWhileRunning);
        Assert.Equal(["info", "rename", "archive", "export"], SlashCommands.SessionSubcommands.Select(s => s.Name));
        Assert.Contains("moxing", SlashCommands.Find("model")!.Keywords);
    }

    [Fact]
    public void FindConfigOptions_MatchesRealCategoriesAndRobustNaming()
    {
        var options = SampleOptions();
        Assert.Equal("model", SlashConfigOptions.Find(options, AcpConfigOptionKind.Model)!.Id);
        Assert.Equal("effort", SlashConfigOptions.Find(options, AcpConfigOptionKind.Thinking)!.Id);
        Assert.Equal("mode", SlashConfigOptions.Find(options, AcpConfigOptionKind.Mode)!.Id);

        var alternate = new List<AcpConfigOption>
        {
            new("session_mode", "Mode", "", "select", "plan", [new AcpConfigOptionValue("plan", "Plan")]),
            new("reasoning_effort", "Reasoning", "", "select", "high", [new AcpConfigOptionValue("high", "High")]),
            new("default", "Model", "model", "select", "m1", [new AcpConfigOptionValue("m1", "M1")]),
        };
        Assert.Equal("session_mode", SlashConfigOptions.Find(alternate, AcpConfigOptionKind.Mode)!.Id);
        Assert.Equal("reasoning_effort", SlashConfigOptions.Find(alternate, AcpConfigOptionKind.Thinking)!.Id);
        Assert.Equal("default", SlashConfigOptions.Find(alternate, AcpConfigOptionKind.Model)!.Id);

        Assert.Null(SlashConfigOptions.Find(Array.Empty<AcpConfigOption>(), AcpConfigOptionKind.Model));
        Assert.Null(SlashConfigOptions.Find([new AcpConfigOption("only_mode", "Mode", "mode", "select", "build", [])], AcpConfigOptionKind.Model));
        Assert.Null(SlashConfigOptions.Find([new AcpConfigOption("only_mode", "Mode", "mode", "select", "build", [])], AcpConfigOptionKind.Thinking));
    }

    [Fact]
    public void MatchValue_EmptyExactIndexPrefixSubstringAndNotFound()
    {
        Assert.Equal(OptionMatchStatus.Empty, SlashConfigOptions.MatchValue(Efforts, "").Status);
        Assert.Equal(OptionMatchStatus.Empty, SlashConfigOptions.MatchValue(Efforts, "   ").Status);

        var exactValue = SlashConfigOptions.MatchValue(Efforts, "high");
        Assert.Equal(OptionMatchStatus.Matched, exactValue.Status);
        Assert.Equal("high", exactValue.Value!.Value);

        var exactName = SlashConfigOptions.MatchValue(Efforts, "DEFAULT");
        Assert.Equal(OptionMatchStatus.Matched, exactName.Status);
        Assert.Equal("default", exactName.Value!.Value);

        var indexed = SlashConfigOptions.MatchValue(Efforts, "2");
        Assert.Equal(OptionMatchStatus.Matched, indexed.Status);
        Assert.Equal("high", indexed.Value!.Value);

        var prefix = SlashConfigOptions.MatchValue(Efforts, "lo");
        Assert.Equal(OptionMatchStatus.Matched, prefix.Status);
        Assert.Equal("low", prefix.Value!.Value);

        var substring = SlashConfigOptions.MatchValue(Efforts, "efau");
        Assert.Equal(OptionMatchStatus.Matched, substring.Status);
        Assert.Equal("default", substring.Value!.Value);

        Assert.Equal(OptionMatchStatus.NotFound, SlashConfigOptions.MatchValue(Efforts, "zzz").Status);
        Assert.Equal(OptionMatchStatus.NotFound, SlashConfigOptions.MatchValue(Efforts, "9").Status);
        Assert.Equal(OptionMatchStatus.NotFound, SlashConfigOptions.MatchValue(Array.Empty<AcpConfigOptionValue>(), "x").Status);
    }

    [Fact]
    public void MatchValue_AmbiguousPrefixAndSubstring_ReturnCandidates()
    {
        var models = SampleOptions()[0].Options;

        var ambiguousPrefix = SlashConfigOptions.MatchValue(models, "deepseek/");
        Assert.Equal(OptionMatchStatus.Ambiguous, ambiguousPrefix.Status);
        Assert.Equal(2, ambiguousPrefix.Candidates.Count);
        Assert.Contains(ambiguousPrefix.Candidates, v => v.Value == "deepseek/deepseek-v4-pro");
        Assert.Contains(ambiguousPrefix.Candidates, v => v.Value == "deepseek/deepseek-flash");

        var ambiguousName = SlashConfigOptions.MatchValue(models, "DeepSeek");
        Assert.Equal(OptionMatchStatus.Ambiguous, ambiguousName.Status);
        Assert.Equal(2, ambiguousName.Candidates.Count);

        var uniqueTail = SlashConfigOptions.MatchValue(models, "flash");
        Assert.Equal(OptionMatchStatus.Matched, uniqueTail.Status);
        Assert.Equal("deepseek/deepseek-flash", uniqueTail.Value!.Value);
    }
}
