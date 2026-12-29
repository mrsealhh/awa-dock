using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AwaDock.Core;

/// <summary>项目注册表中的一条不可变项目记录。</summary>
public sealed record ProjectEntry(
    string Id,
    string Name,
    string Path,
    bool Pinned,
    DateTimeOffset CreatedAt,
    DateTimeOffset LastOpenedAt,
    string Color,
    string Branch);

/// <summary>
/// 不可变的多项目注册表：路径规范化 / 去重、显示名推导、固定优先 + 最近打开排序，
/// 以及 NativeAOT / WASM 安全的手工 JSON 编解码（不依赖反射）。
/// 不存在的目录仍保留记录，由调用方通过 <see cref="Exists"/> 标记缺失。
/// </summary>
public sealed class ProjectRegistry
{
    public const int FormatVersion = 1;
    public const int MaxNameLength = 80;
    public const int MaxBranchLength = 160;

    static readonly string[] AccentColors = ["blue", "violet", "rose", "amber", "emerald", "cyan", "indigo", "teal"];

    public static readonly ProjectRegistry Empty = new(Array.Empty<ProjectEntry>());

    readonly ProjectEntry[] _projects;

    ProjectRegistry(ProjectEntry[] projects)
    {
        _projects = projects;
    }

    public IReadOnlyList<ProjectEntry> Projects => _projects;

    public int Count => _projects.Length;

    // ---------------------------------------------------------------- lookup

    public ProjectEntry? FindById(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        string key = id.Trim();
        foreach (var p in _projects)
            if (string.Equals(p.Id, key, StringComparison.Ordinal)) return p;
        return null;
    }

    public ProjectEntry? FindByPath(string? path)
    {
        string norm = NormalizePath(path);
        if (norm.Length == 0) return null;
        foreach (var p in _projects)
            if (PathsEqual(p.Path, norm)) return p;
        return null;
    }

    public ProjectEntry? Find(string? idOrPath)
    {
        if (string.IsNullOrWhiteSpace(idOrPath)) return null;
        return FindById(idOrPath) ?? FindByPath(idOrPath);
    }

    /// <summary>排序：固定项目优先，其次按最近打开时间倒序，再按名称与 Id 稳定排序。</summary>
    public IReadOnlyList<ProjectEntry> Sorted() =>
        _projects
            .OrderBy(p => p.Pinned ? 0 : 1)
            .ThenByDescending(p => p.LastOpenedAt)
            .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(p => p.Id, StringComparer.Ordinal)
            .ToArray();

    public IReadOnlyList<ProjectEntry> Pinned() =>
        Sorted().Where(p => p.Pinned).ToArray();

    public IReadOnlyList<ProjectEntry> Recent() =>
        Sorted().Where(p => !p.Pinned).ToArray();

    // ---------------------------------------------------------------- mutations (return new immutable registry)

    /// <summary>
    /// 登记一个项目；若同一路径（Windows 大小写不敏感）已存在则复用原记录并刷新最近打开时间，
    /// 可选覆盖名称 / 分支 / 颜色或固定状态。
    /// </summary>
    public ProjectRegistry Add(
        string? path,
        string? name = null,
        DateTimeOffset? now = null,
        bool pinned = false,
        string? color = null,
        string? branch = null)
    {
        string norm = NormalizePath(path);
        if (norm.Length == 0) return this;
        DateTimeOffset at = now ?? DateTimeOffset.UtcNow;
        int existingIndex = IndexOfPath(norm);
        if (existingIndex >= 0)
        {
            var existing = _projects[existingIndex];
            string nextName = string.IsNullOrWhiteSpace(name) ? existing.Name : NormalizeName(name);
            string nextBranch = branch is null ? existing.Branch : NormalizeBranch(branch);
            string nextColor = string.IsNullOrWhiteSpace(color) ? existing.Color : NormalizeColor(color!, existing.Color);
            var updated = existing with
            {
                Name = nextName.Length == 0 ? existing.Name : nextName,
                Branch = nextBranch,
                Color = nextColor,
                Pinned = pinned || existing.Pinned,
                LastOpenedAt = at,
            };
            var copy = (ProjectEntry[])_projects.Clone();
            copy[existingIndex] = updated;
            return new ProjectRegistry(copy);
        }

        string clean = NormalizeName(name);
        if (clean.Length == 0) clean = DeriveName(norm);
        string id = NextId();
        string pickedColor = string.IsNullOrWhiteSpace(color) ? AccentColors[StableColorIndex(norm) % AccentColors.Length] : NormalizeColor(color!, AccentColors[StableColorIndex(norm) % AccentColors.Length]);
        var entry = new ProjectEntry(
            id,
            clean,
            norm,
            pinned,
            at,
            at,
            pickedColor,
            NormalizeBranch(branch));
        var next = new ProjectEntry[_projects.Length + 1];
        Array.Copy(_projects, next, _projects.Length);
        next[^1] = entry;
        return new ProjectRegistry(next);
    }

    /// <summary>删除项目（按 Id 或路径匹配）；只移出注册表，不影响磁盘与调用方数据。</summary>
    public ProjectRegistry Remove(string? idOrPath)
    {
        var target = Find(idOrPath);
        if (target is null) return this;
        var next = new List<ProjectEntry>(_projects.Length);
        foreach (var p in _projects)
            if (!string.Equals(p.Id, target.Id, StringComparison.Ordinal)) next.Add(p);
        if (next.Count == _projects.Length) return this;
        return new ProjectRegistry(next.ToArray());
    }

    /// <summary>重命名项目；空白名称不生效，返回原注册表。</summary>
    public ProjectRegistry Rename(string? id, string? name)
    {
        int idx = IndexOfId(id);
        if (idx < 0) return this;
        string clean = NormalizeName(name);
        if (clean.Length == 0) return this;
        var existing = _projects[idx];
        if (string.Equals(existing.Name, clean, StringComparison.Ordinal)) return this;
        var copy = (ProjectEntry[])_projects.Clone();
        copy[idx] = existing with { Name = clean };
        return new ProjectRegistry(copy);
    }

    public ProjectRegistry SetPinned(string? id, bool pinned)
    {
        int idx = IndexOfId(id);
        if (idx < 0) return this;
        var existing = _projects[idx];
        if (existing.Pinned == pinned) return this;
        var copy = (ProjectEntry[])_projects.Clone();
        copy[idx] = existing with { Pinned = pinned };
        return new ProjectRegistry(copy);
    }

    /// <summary>
    /// 把项目重新定位到新的本机目录（保持 Id / 名称 / 颜色 / 固定状态），路径规范化后更新；
    /// 若目标路径已被另一个项目登记，则把当前项目去重移除、保留已存在的目标项目。
    /// 空白路径或找不到项目时返回原注册表。
    /// </summary>
    public ProjectRegistry Relocate(string? id, string? newPath)
    {
        int idx = IndexOfId(id);
        if (idx < 0) return this;
        string norm = NormalizePath(newPath);
        if (norm.Length == 0) return this;
        var existing = _projects[idx];
        if (PathsEqual(existing.Path, norm)) return this;
        int dup = IndexOfPath(norm);
        if (dup >= 0)
        {
            var kept = new List<ProjectEntry>(_projects.Length - 1);
            for (int i = 0; i < _projects.Length; i++)
                if (i != idx) kept.Add(_projects[i]);
            return new ProjectRegistry(kept.ToArray());
        }
        var copy = (ProjectEntry[])_projects.Clone();
        copy[idx] = existing with { Path = norm, Branch = string.Empty };
        return new ProjectRegistry(copy);
    }

    public ProjectRegistry Touch(string? id, DateTimeOffset? now = null)
    {
        int idx = IndexOfId(id);
        if (idx < 0) return this;
        var existing = _projects[idx];
        var copy = (ProjectEntry[])_projects.Clone();
        copy[idx] = existing with { LastOpenedAt = now ?? DateTimeOffset.UtcNow };
        return new ProjectRegistry(copy);
    }

    public ProjectRegistry SetBranch(string? id, string? branch)
    {
        int idx = IndexOfId(id);
        if (idx < 0) return this;
        string next = NormalizeBranch(branch);
        var existing = _projects[idx];
        if (string.Equals(existing.Branch, next, StringComparison.Ordinal)) return this;
        var copy = (ProjectEntry[])_projects.Clone();
        copy[idx] = existing with { Branch = next };
        return new ProjectRegistry(copy);
    }

    public ProjectRegistry SetColor(string? id, string? color)
    {
        int idx = IndexOfId(id);
        if (idx < 0) return this;
        var existing = _projects[idx];
        string next = string.IsNullOrWhiteSpace(color) ? existing.Color : NormalizeColor(color!, existing.Color);
        if (string.Equals(existing.Color, next, StringComparison.Ordinal)) return this;
        var copy = (ProjectEntry[])_projects.Clone();
        copy[idx] = existing with { Color = next };
        return new ProjectRegistry(copy);
    }

    int IndexOfId(string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return -1;
        string key = id.Trim();
        for (int i = 0; i < _projects.Length; i++)
            if (string.Equals(_projects[i].Id, key, StringComparison.Ordinal)) return i;
        return -1;
    }

    int IndexOfPath(string normalizedPath)
    {
        for (int i = 0; i < _projects.Length; i++)
            if (PathsEqual(_projects[i].Path, normalizedPath)) return i;
        return -1;
    }

    string NextId()
    {
        int max = 0;
        foreach (var p in _projects)
        {
            if (p.Id.Length > 1 && p.Id[0] == 'p' &&
                int.TryParse(p.Id.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int n) &&
                n > max)
                max = n;
        }
        while (true)
        {
            max++;
            string candidate = "p" + max.ToString(CultureInfo.InvariantCulture);
            if (IndexOfId(candidate) < 0) return candidate;
        }
    }

    // ---------------------------------------------------------------- normalization / display helpers

    /// <summary>
    /// 规范化项目路径：去空白与包裹引号，统一为反斜杠，压缩重复分隔符，去掉末尾分隔符
    /// （保留盘符根目录如 C:\）。空的或仅空白的路径返回空字符串。
    /// </summary>
    public static string NormalizePath(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        string p = raw.Trim();
        if (p.Length >= 2 && p[0] == '"' && p[^1] == '"') p = p[1..^1].Trim();
        if (p.Length == 0) return string.Empty;
        p = p.Replace('/', '\\');

        bool unc = p.Length >= 2 && p[0] == '\\' && p[1] == '\\';
        var sb = new StringBuilder(p.Length);
        for (int i = 0; i < p.Length; i++)
        {
            char c = p[i];
            if (c == '\\' && sb.Length > 0 && sb[^1] == '\\')
            {
                if (unc && sb.Length < 2) sb.Append(c);
                continue;
            }
            sb.Append(c);
        }
        p = sb.ToString();
        while (p.Length > 3 && p.EndsWith("\\", StringComparison.Ordinal))
            p = p[..^1];
        if (p.Length == 2 && p[1] == ':') p += "\\";
        if (p.Length == 3 && p[1] == ':' && p[2] == '\\') return p;
        return p;
    }

    /// <summary>Windows 语义的路径比较：规范化后大小写不敏感。</summary>
    public static bool PathsEqual(string? a, string? b)
    {
        string na = NormalizePath(a);
        string nb = NormalizePath(b);
        if (na.Length == 0 || nb.Length == 0) return na.Length == 0 && nb.Length == 0;
        return string.Equals(na, nb, StringComparison.OrdinalIgnoreCase);
    }

    public static bool Exists(string? path)
    {
        string norm = NormalizePath(path);
        if (norm.Length == 0) return false;
        try
        {
            return Directory.Exists(norm);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>从路径末段推导项目显示名；根路径保留盘符形式。</summary>
    public static string DeriveName(string? path)
    {
        string norm = NormalizePath(path);
        if (norm.Length == 0) return "Project";
        if (norm.Length <= 3 && norm.Length >= 2 && norm[1] == ':') return norm;
        string trimmed = norm.TrimEnd('\\');
        int i = trimmed.LastIndexOf('\\');
        string name = i >= 0 && i < trimmed.Length - 1 ? trimmed[(i + 1)..] : trimmed;
        if (name.Length == 0) name = norm;
        return ClipName(name);
    }

    /// <summary>清理项目名称：替换换行、压缩空白、裁剪长度；空值返回空字符串。</summary>
    public static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return string.Empty;
        string raw = name.Replace("\r", " ").Replace("\n", " ").Replace("\t", " ").Trim();
        var sb = new StringBuilder(raw.Length);
        bool prevSpace = false;
        foreach (char c in raw)
        {
            bool space = char.IsWhiteSpace(c);
            if (space)
            {
                if (prevSpace) continue;
                sb.Append(' ');
                prevSpace = true;
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }
        return ClipName(sb.ToString().Trim());
    }

    static string ClipName(string name)
    {
        if (name.Length <= MaxNameLength) return name;
        int cut = MaxNameLength - 1;
        if (cut > 0 && char.IsHighSurrogate(name[cut - 1])) cut--;
        return name[..cut] + "…";
    }

    static string NormalizeBranch(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch)) return string.Empty;
        string raw = branch.Replace("\r", " ").Replace("\n", " ").Trim();
        return raw.Length <= MaxBranchLength ? raw : raw[..MaxBranchLength];
    }

    static string NormalizeColor(string color, string fallback)
    {
        string c = color.Trim().ToLowerInvariant();
        if (c.Length == 0) return fallback;
        foreach (string known in AccentColors)
            if (c == known) return c;
        return c.Length <= 24 ? c : c[..24];
    }

    static int StableColorIndex(string normalizedPath)
    {
        int hash = 17;
        foreach (char c in normalizedPath)
        {
            char lower = char.ToLowerInvariant(c);
            hash = unchecked(hash * 31 + lower);
        }
        int mod = hash % AccentColors.Length;
        return mod < 0 ? mod + AccentColors.Length : mod;
    }

    // ---------------------------------------------------------------- AOT-safe JSON codec

    public string Serialize()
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
            w.WriteStartArray("projects");
            foreach (var p in _projects)
            {
                w.WriteStartObject();
                w.WriteString("id", p.Id);
                w.WriteString("name", p.Name);
                w.WriteString("path", p.Path);
                w.WriteBoolean("pinned", p.Pinned);
                w.WriteString("createdAt", p.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
                w.WriteString("lastOpenedAt", p.LastOpenedAt.ToString("O", CultureInfo.InvariantCulture));
                if (p.Color.Length > 0) w.WriteString("color", p.Color);
                if (p.Branch.Length > 0) w.WriteString("branch", p.Branch);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static ProjectRegistry Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return Empty;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Empty;
            if (!root.TryGetProperty("projects", out var arr) || arr.ValueKind != JsonValueKind.Array) return Empty;

            var list = new List<ProjectEntry>();
            var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            int autoSeq = 0;
            foreach (var node in arr.EnumerateArray())
            {
                if (node.ValueKind != JsonValueKind.Object) continue;
                string path = NormalizePath(ReadString(node, "path"));
                if (path.Length == 0) continue;
                if (!seenPaths.Add(path)) continue;

                string id = (ReadString(node, "id") ?? string.Empty).Trim();
                if (id.Length == 0 || seenIds.Contains(id))
                {
                    do { autoSeq++; id = "p" + autoSeq.ToString(CultureInfo.InvariantCulture); }
                    while (seenIds.Contains(id));
                }
                seenIds.Add(id);

                string rawName = NormalizeName(ReadString(node, "name"));
                string name = rawName.Length > 0 ? rawName : DeriveName(path);
                bool pinned = ReadBool(node, "pinned");
                DateTimeOffset created = ReadTime(node, "createdAt");
                DateTimeOffset last = ReadTime(node, "lastOpenedAt");
                if (last == DateTimeOffset.MinValue) last = created;
                string color = NormalizeColor(ReadString(node, "color") ?? string.Empty, AccentColors[StableColorIndex(path) % AccentColors.Length]);
                string branch = NormalizeBranch(ReadString(node, "branch"));

                list.Add(new ProjectEntry(id, name, path, pinned, created, last, color, branch));
            }
            return list.Count == 0 ? Empty : new ProjectRegistry(list.ToArray());
        }
        catch
        {
            return Empty;
        }
    }

    /// <summary>从已有记录构建注册表（自动去重路径 / Id，并规范字段）。</summary>
    public static ProjectRegistry From(IEnumerable<ProjectEntry?>? entries)
    {
        if (entries is null) return Empty;
        var list = new List<ProjectEntry>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        int seq = 0;
        foreach (var raw in entries)
        {
            if (raw is null) continue;
            string path = NormalizePath(raw.Path);
            if (path.Length == 0) continue;
            if (!seenPaths.Add(path)) continue;
            string id = (raw.Id ?? string.Empty).Trim();
            if (id.Length == 0 || seenIds.Contains(id))
            {
                do { seq++; id = "p" + seq.ToString(CultureInfo.InvariantCulture); }
                while (seenIds.Contains(id));
            }
            seenIds.Add(id);
            string name = NormalizeName(raw.Name);
            if (name.Length == 0) name = DeriveName(path);
            string color = NormalizeColor(raw.Color ?? string.Empty, AccentColors[StableColorIndex(path) % AccentColors.Length]);
            list.Add(new ProjectEntry(id, name, path, raw.Pinned, raw.CreatedAt, raw.LastOpenedAt, color, NormalizeBranch(raw.Branch)));
        }
        return list.Count == 0 ? Empty : new ProjectRegistry(list.ToArray());
    }

    static string? ReadString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.String) return null;
        return el.GetString();
    }

    static bool ReadBool(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el)) return false;
        if (el.ValueKind == JsonValueKind.True) return true;
        if (el.ValueKind == JsonValueKind.False) return false;
        return false;
    }

    static DateTimeOffset ReadTime(JsonElement obj, string name)
    {
        string? raw = ReadString(obj, name);
        if (string.IsNullOrWhiteSpace(raw)) return DateTimeOffset.MinValue;
        if (DateTimeOffset.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value)) return value;
        return DateTimeOffset.MinValue;
    }
}
