using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using AwaDock.Core;
using Xunit;

namespace AwaDock.CoreTests;

public sealed class V2FeatureTests
{
    // ---------------------------------------------------------------- Tool Gateway

    [Fact]
    public void ToolGateway_ExposesOnlyToolSearch_AndSearchesPinnedOrManifestTools()
    {
        string manifest = ToolHubApply.BuildWorkspaceManifestJson(
            ToolHub.BuiltInTools,
            ["local:git.status"],
            new ToolHubBudget(4, ToolHub.DefaultMaxManifestChars, ToolHub.DefaultMaxDescriptionChars));
        var gw = ToolGateway.FromManifestJson(manifest, includeBuiltIns: true);
        Assert.True(gw.Manifest.Available);

        string? init = gw.HandleLine("""{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1"}}}""");
        Assert.NotNull(init);
        using (var doc = JsonDocument.Parse(init!))
        {
            Assert.Equal("awadock-tool-gateway", doc.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
        }

        string? list = gw.HandleLine("""{"jsonrpc":"2.0","id":2,"method":"tools/list"}""");
        using (var doc = JsonDocument.Parse(list!))
        {
            var tools = doc.RootElement.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
            Assert.Equal(2, tools.Count);
            Assert.Equal("tool_search", tools[0].GetProperty("name").GetString());
            Assert.Equal("tool_invoke", tools[1].GetProperty("name").GetString());
            Assert.Equal("object", tools[1].GetProperty("inputSchema").GetProperty("type").GetString());
            Assert.Equal("string", tools[1].GetProperty("inputSchema").GetProperty("properties").GetProperty("name").GetProperty("type").GetString());
            Assert.Equal("object", tools[1].GetProperty("inputSchema").GetProperty("properties").GetProperty("arguments").GetProperty("type").GetString());
        }

        string? call = gw.HandleLine("""{"jsonrpc":"2.0","id":3,"method":"tools/call","params":{"name":"tool_search","arguments":{"query":"git status"}}}""");
        Assert.NotNull(call);
        Assert.Contains("git_status", call);
        Assert.Contains("structuredContent", call);
        using (var unknown = JsonDocument.Parse(gw.HandleLine("""{"jsonrpc":"2.0","id":4,"method":"tools/call","params":{"name":"read_file","arguments":{}}}""")!))
        {
            Assert.True(unknown.RootElement.GetProperty("result").GetProperty("isError").GetBoolean());
            Assert.Contains("未知工具", unknown.RootElement.GetRawText());
        }
        Assert.Null(gw.HandleLine("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
        Assert.Equal(-32700, JsonDocument.Parse(gw.HandleLine("{not json")!).RootElement.GetProperty("error").GetProperty("code").GetInt32());
    }

    [Fact]
    public void ToolGatewayConfig_MergesIntoExistingOpenCodeConfig_PreservingOtherFields()
    {
        string existing = """{"$schema":"https://opencode.ai/config.json","mcp":{"other":{"type":"local","command":["x"]}},"plugin":["p"]}""";
        Assert.True(ToolGatewayConfig.TryApplyToConfigText(existing, "C:\\apps\\AwaDock.exe", "C:\\work\\repo", out string updated, out string error), error);
        Assert.True(ToolGatewayConfig.ConfigHasGateway(updated));
        using var doc = JsonDocument.Parse(updated);
        Assert.Equal("https://opencode.ai/config.json", doc.RootElement.GetProperty("$schema").GetString());
        Assert.True(doc.RootElement.GetProperty("mcp").TryGetProperty("other", out _));
        Assert.True(doc.RootElement.GetProperty("mcp").TryGetProperty(ToolGateway.McpServerKey, out var gw));
        Assert.Equal("local", gw.GetProperty("type").GetString());
        Assert.Contains("tool-gateway", gw.GetProperty("command").EnumerateArray().Select(x => x.GetString()));
        // 无效 JSON 不得被覆盖
        Assert.False(ToolGatewayConfig.TryApplyToConfigText("{broken", null, null, out _, out string badError));
        Assert.NotEqual(string.Empty, badError);
        Assert.Contains("tool-gateway", ToolGateway.BuildGatewayCommand("AwaDock.exe", "ws"));
    }

    // ---------------------------------------------------------------- Document Preview

    static byte[] ZipOf(params (string Name, string Text)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, text) in entries)
            {
                var e = zip.CreateEntry(name);
                using var s = e.Open();
                byte[] data = Encoding.UTF8.GetBytes(text);
                s.Write(data, 0, data.Length);
            }
        }
        return ms.ToArray();
    }

    [Fact]
    public void DocumentPreview_ParsesDocx_AndRejectsCorruptZip()
    {
        string xml = """<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Hello</w:t></w:r><w:r><w:t> AwaDock</w:t></w:r></w:p><w:p><w:r><w:t>Second line</w:t></w:r></w:p></w:body></w:document>""";
        var p = DocumentPreviewer.TryPreview(ZipOf(("word/document.xml", xml)), "docs/report.docx");
        Assert.True(p.Ok);
        Assert.Equal(DocumentPreviewKind.Docx, p.Kind);
        Assert.Contains("Hello AwaDock", p.Text);
        Assert.Contains("Second line", p.Text);
        Assert.Contains(p.Metadata, m => m.Contains("段落数"));

        var bad = DocumentPreviewer.TryPreview(new byte[] { 1, 2, 3, 4 }, "bad.docx");
        Assert.False(bad.Ok);
        Assert.NotEqual(string.Empty, bad.Error);
    }

    [Fact]
    public void DocumentPreview_ParsesPdf_AndWaveAudio_AndMp4Video()
    {
        string pdf = "%PDF-1.4\n1 0 obj\n<< /Type /Catalog >>\nendobj\n2 0 obj\n<< /Type /Page /Length 26 >>\nstream\nBT (Hello PDF) Tj ET\nendstream\nendobj\n%%EOF";
        var p = DocumentPreviewer.TryPreview(Encoding.ASCII.GetBytes(pdf), "doc.pdf");
        Assert.True(p.Ok);
        Assert.Equal(DocumentPreviewKind.Pdf, p.Kind);
        Assert.Contains("PDF 版本：1.4", string.Join("\n", p.Metadata));
        Assert.Contains("Hello PDF", p.Text);

        // Minimal WAV: 1 channel, 8000 Hz, 16-bit, 16000 data bytes = 1 second.
        using var ms = new MemoryStream();
        using (var bw = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
        {
            bw.Write(Encoding.ASCII.GetBytes("RIFF")); bw.Write(36 + 16000); bw.Write(Encoding.ASCII.GetBytes("WAVE"));
            bw.Write(Encoding.ASCII.GetBytes("fmt ")); bw.Write(16); bw.Write((short)1); bw.Write((short)1); bw.Write(8000); bw.Write(16000); bw.Write((short)2); bw.Write((short)16);
            bw.Write(Encoding.ASCII.GetBytes("data")); bw.Write(16000); bw.Write(new byte[16000]);
        }
        var wav = DocumentPreviewer.TryPreview(ms.ToArray(), "sound.wav");
        Assert.True(wav.Ok);
        Assert.Equal(DocumentPreviewKind.Audio, wav.Kind);
        string wavMeta = string.Join("\n", wav.Metadata);
        Assert.Contains("声道数：1", wavMeta);
        Assert.Contains("8000 Hz", wavMeta);
        Assert.Contains("时长：0:01", wavMeta);

        // Minimal MP4 ftyp + moov/mvhd (timescale 1000, duration 2500ms).
        using var mp4 = new MemoryStream();
        static void WriteU32(BinaryWriter w, int v) { w.Write((byte)(v >> 24)); w.Write((byte)(v >> 16)); w.Write((byte)(v >> 8)); w.Write((byte)v); }
        void Box(string type, byte[] body) { using var w = new BinaryWriter(mp4, Encoding.ASCII, leaveOpen: true); WriteU32(w, body.Length + 8); w.Write(Encoding.ASCII.GetBytes(type)); w.Write(body); }
        Box("ftyp", Encoding.ASCII.GetBytes("isom\0\0\0\0isom"));
        using (var mvhd = new MemoryStream())
        {
            using (var w = new BinaryWriter(mvhd, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(new byte[] { 0, 0, 0, 0 }); // version+flags
                WriteU32(w, 0); WriteU32(w, 0); // creation/mod
                WriteU32(w, 1000); // timescale
                WriteU32(w, 2500); // duration
                w.Write(new byte[80]);
            }
            byte[] mvhdBytes = mvhd.ToArray();
            using var moovBody = new MemoryStream();
            using (var w2 = new BinaryWriter(moovBody, Encoding.ASCII, leaveOpen: true))
            {
                WriteU32(w2, mvhdBytes.Length + 8); w2.Write(Encoding.ASCII.GetBytes("mvhd")); w2.Write(mvhdBytes);
            }
            Box("moov", moovBody.ToArray());
        }
        var video = DocumentPreviewer.TryPreview(mp4.ToArray(), "clip.mp4");
        Assert.True(video.Ok);
        Assert.Equal(DocumentPreviewKind.Video, video.Kind);
        Assert.Contains("时长：0:02", string.Join("\n", video.Metadata));
    }

    // ---------------------------------------------------------------- Catalog Trust

    [Fact]
    public void CatalogTrust_VerifiesDemoSignedCatalog_AndDetectsUnsignedUnknownTampered()
    {
        var trust = CatalogTrustStore.CreateDemo();
        var verified = CatalogTrust.VerifyCatalogSignature(CatalogTrust.DemoSignedCatalogJson, trust.Keys);
        Assert.Equal(CatalogTrustStatus.Verified, verified.Status);
        Assert.True(verified.IsTrusted);
        Assert.Equal(CatalogTrust.DemoKeyId, verified.KeyId);

        string unsignedJson = CapabilityLibrary.SerializeCatalog(CapabilityLibrary.DemoCatalog);
        var unsigned = CatalogTrust.VerifyCatalogSignature(unsignedJson, trust.Keys);
        Assert.Equal(CatalogTrustStatus.Unsigned, unsigned.Status);
        Assert.True(unsigned.RequiresAcknowledgment);

        var unknown = CatalogTrust.VerifyCatalogSignature(CatalogTrust.DemoSignedCatalogJson, CatalogTrustStore.Empty.Keys);
        Assert.Equal(CatalogTrustStatus.UntrustedKey, unknown.Status);

        string tampered = CatalogTrust.DemoSignedCatalogJson.Replace("AwaDock 演示能力目录", "Tampered Catalog");
        var invalid = CatalogTrust.VerifyCatalogSignature(tampered, trust.Keys);
        Assert.Equal(CatalogTrustStatus.InvalidSignature, invalid.Status);
    }

    [Fact]
    public void CatalogTrustStore_AddRemoveKey_ComputesFingerprintAndRejectsDuplicates()
    {
        string pem = CatalogTrust.DemoPublicKeyPem;
        Assert.True(CatalogTrust.TryValidatePublicKey(pem, out string normalized, out string algorithm, out string error), error);
        Assert.Equal(CatalogTrust.AlgorithmEcdsaP256, algorithm);
        Assert.False(string.IsNullOrWhiteSpace(CatalogTrust.ComputeFingerprint(normalized)));

        Assert.True(CatalogTrustStore.AddKey(CatalogTrustStore.Empty, "my key", pem, out var next, out var key, out error, "team-key-1"));
        Assert.NotNull(key);
        Assert.Equal("team-key-1", key!.KeyId);
        Assert.Equal(64, key.Fingerprint.Length);
        Assert.True(CatalogTrustStore.TryParse(next.ToJson(), out var parsedStore, out string parseError), parseError);
        Assert.Equal("team-key-1", parsedStore.Find("team-key-1")!.KeyId);
        Assert.False(CatalogTrustStore.AddKey(next, "dup", pem, out _, out _, out string dupError));
        Assert.Contains("信任列表", dupError);
        Assert.True(CatalogTrustStore.RemoveKey(next, "team-key-1", out var removed, out error));
        Assert.Empty(removed.Keys);
        Assert.False(CatalogTrust.VerifyCatalogSignature(CatalogTrust.DemoSignedCatalogJson, removed.Keys).IsTrusted);
    }

    [Fact]
    public void CatalogTrust_UpdateStatus_DetectsNewerVersionAndCatalogVersion()
    {
        var pack = new CapabilityPack("p1", "Pack", "", CapabilityKind.Skill, "2.0.0", "", "", Array.Empty<string>(), 0, "", Array.Empty<CapabilityFile>(), null, "");
        var installed = new InstalledCapability("p1", "1.0.0", "Pack", CapabilityKind.Skill, "now", Array.Empty<string>(), "", "", null) { CatalogVersion = "2026.1" };
        var st = CatalogTrust.GetUpdateStatus(pack, installed, "2026.1");
        Assert.Equal(CapabilityUpdateKind.UpdateAvailable, st.Kind);
        Assert.True(st.HasUpdate);
        var upToDate = CatalogTrust.GetUpdateStatus(pack with { Version = "1.0.0" }, installed, "2026.2");
        Assert.Equal(CapabilityUpdateKind.UpdateAvailable, upToDate.Kind);
        var same = CatalogTrust.GetUpdateStatus(pack with { Version = "1.0.0" }, installed, "2026.1");
        Assert.Equal(CapabilityUpdateKind.UpToDate, same.Kind);
    }

    // ---------------------------------------------------------------- Support Bundle Archive

    [Fact]
    public void SupportBundleArchive_BuildsDeterministicZip_WithManifestAndRedactionStats()
    {
        var input = new SupportBundleInput(
            AppVersion: "2.0.0", Platform: "Test", Workspace: @"C:\Users\alice\repo",
            Entries: new[]
            {
                DiagnosticLog.Create(1, LogLevel.Error, "agent", "failed", "Authorization: Bearer abcdefghijklmnop1234567890 sk-1234567890abcdefghijklmnop and C:\\Users\\alice\\repo", "", @"C:\Users\alice\repo"),
            });
        var opts = new SupportBundleOptions(GeneratedAt: new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        var a = SupportBundleArchive.Build(input, opts);
        var b = SupportBundleArchive.Build(input, opts);
        Assert.Equal(a.Zip, b.Zip);
        Assert.True(a.Zip.Length > 0);
        Assert.Equal(SupportBundle.FormatVersion, JsonDocument.Parse(a.Manifest).RootElement.GetProperty("formatVersion").GetInt32());
        Assert.True(a.Redaction.Total > 0);
        Assert.DoesNotContain("abcdefghijklmnop1234567890", a.Markdown);
        Assert.DoesNotContain("alice", a.Markdown);

        using var zip = new ZipArchive(new MemoryStream(a.Zip), ZipArchiveMode.Read);
        Assert.Equal(new[] { "bundle.md", "bundle.json", "manifest.json" }, zip.Entries.Select(e => e.FullName).ToArray());
        string manifest = new StreamReader(zip.GetEntry("manifest.json")!.Open()).ReadToEnd();
        using var mdoc = JsonDocument.Parse(manifest);
        var files = mdoc.RootElement.GetProperty("files").EnumerateArray().ToList();
        Assert.Equal(2, files.Count);
        Assert.Equal(SupportBundleArchive.Sha256Hex(Encoding.UTF8.GetBytes(a.Markdown)), files[0].GetProperty("sha256").GetString());
        Assert.All(files, f => Assert.Equal(64, f.GetProperty("sha256").GetString()!.Length));

        Assert.Equal("awadock-support-20260102-030405.zip", SupportBundleArchive.DefaultFileName("zip", opts.GeneratedAt));
        Assert.Equal("zip", SupportBundleArchive.NormalizeFormat(".ZIP"));
        Assert.Equal("bundle", SupportBundleArchive.SanitizeFileComponent("../.."));
        string baseDir = Path.Combine(Path.GetTempPath(), "awadock-test");
        Assert.Equal(Path.Combine(Path.GetFullPath(baseDir), "x.zip"), SupportBundleArchive.ResolveSavePath(baseDir, "x.zip", "x.zip", out _));
        Assert.Equal(string.Empty, SupportBundleArchive.ResolveSavePath(baseDir, "../evil.zip", "x.zip", out string pathErr));
        Assert.NotEqual(string.Empty, pathErr);
        Assert.Equal(string.Empty, SupportBundleArchive.ResolveSavePath(baseDir, "evil.exe", "x.zip", out _));
    }

    [Fact]
    public void DiagnosticsLog_RedactSecretsCounts_CountsKindsAndKeepsExistingBehavior()
    {
        string raw = "Bearer abcdefghijklmnop123456 sk-1234567890abcdef password=\"hunter2\" plain=ok";
        string redacted = DiagnosticLog.RedactSecrets(raw);
        Assert.DoesNotContain("abcdefghijklmnop123456", redacted);
        Assert.DoesNotContain("sk-1234567890abcdef", redacted);
        Assert.DoesNotContain("hunter2", redacted);
        var counts = DiagnosticLog.RedactSecretsCounts(raw);
        Assert.True(counts.Bearer >= 1);
        Assert.True(counts.TokenPrefix >= 1);
        Assert.True(counts.SensitiveKey >= 1);
    }
}
