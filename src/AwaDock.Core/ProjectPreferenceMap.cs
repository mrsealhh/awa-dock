using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AwaDock.Core;

/// <summary>
/// 以规范化项目路径（workspace）为 key 的字符串映射编解码器（AOT / WASM 安全，不依赖反射）。
/// 用于按项目隔离 Dock 布局（awadock.dock.v2）与记录每个项目上次打开的活动会话。
/// </summary>
public static class ProjectPreferenceMap
{
    public const int FormatVersion = 1;

    public static string Serialize(IEnumerable<KeyValuePair<string, string>>? entries)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = false,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        }))
        {
            w.WriteStartObject();
            w.WriteNumber("version", FormatVersion);
            w.WriteStartObject("entries");
            if (entries is not null)
            {
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in entries)
                {
                    string key = ProjectRegistry.NormalizePath(kv.Key);
                    string value = kv.Value ?? string.Empty;
                    if (key.Length == 0 || value.Length == 0) continue;
                    if (!seen.Add(key)) continue;
                    w.WriteString(key, value);
                }
            }
            w.WriteEndObject();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static Dictionary<string, string> Deserialize(string? json)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(json)) return result;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return result;
            if (!root.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Object)
                return result;
            foreach (var prop in entries.EnumerateObject())
            {
                string key = ProjectRegistry.NormalizePath(prop.Name);
                if (key.Length == 0) continue;
                if (prop.Value.ValueKind != JsonValueKind.String) continue;
                string value = prop.Value.GetString() ?? string.Empty;
                if (value.Length == 0) continue;
                result[key] = value;
            }
        }
        catch
        {
            result.Clear();
        }
        return result;
    }
}
