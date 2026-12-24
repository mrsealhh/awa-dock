using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwaDock.Core;
using AwaDock.Services;

namespace AwaDock.Desktop.Services;

public sealed partial class DesktopHostServices : IExtensionsHost
{
    static readonly UTF8Encoding ExtUtf8NoBom = new(false);

    public Task<ExtensionsSnapshot> LoadExtensionsAsync(string workspace, CancellationToken ct) =>
        Task.Run(() => LoadExtensionsCore(workspace, ct), ct);

    public Task<ExtensionsMutationResult> SaveExtensionsAsync(string workspace, ExtensionsConfigMutation mutation, CancellationToken ct) =>
        Task.Run(() => SaveExtensionsCore(workspace, mutation, ct), ct);

    static ExtensionsSnapshot LoadExtensionsCore(string workspace, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string configPath = ExtensionsCatalog.ConfigPathFor(workspace);
        string? full = WorkspaceFiles.NormalizeWorkspacePath(workspace, ExtensionsCatalog.ConfigFileName);
        if (full is null)
        {
            return new ExtensionsSnapshot(configPath, false, Array.Empty<McpServer>(), Array.Empty<ExtensionSkill>(), Array.Empty<ExtensionPlugin>(), "无效的工作区路径");
        }
        var skills = DiscoverSkills(workspace, ct);
        bool exists;
        try
        {
            exists = File.Exists(full);
        }
        catch (Exception ex)
        {
            return new ExtensionsSnapshot(full, false, Array.Empty<McpServer>(), skills, Array.Empty<ExtensionPlugin>(), "无法检查 opencode.json：" + ex.Message);
        }
        if (!exists)
        {
            return new ExtensionsSnapshot(full, false, Array.Empty<McpServer>(), skills, Array.Empty<ExtensionPlugin>(), string.Empty);
        }
        if (!TryReadConfig(full, out string text, out string readError))
        {
            return new ExtensionsSnapshot(full, true, Array.Empty<McpServer>(), skills, Array.Empty<ExtensionPlugin>(), readError);
        }
        return ExtensionsCatalog.ParseJsonSnapshot(text, full, true, skills);
    }

    static ExtensionsMutationResult SaveExtensionsCore(string workspace, ExtensionsConfigMutation mutation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string configPath = ExtensionsCatalog.ConfigPathFor(workspace);
        string? full = WorkspaceFiles.NormalizeWorkspacePath(workspace, ExtensionsCatalog.ConfigFileName);
        var skills = DiscoverSkills(workspace, ct);
        if (full is null)
        {
            var bad = ExtensionsSnapshot.Empty(configPath, "无效的工作区路径");
            return new ExtensionsMutationResult(false, bad, bad.Error, string.Empty);
        }
        if (string.IsNullOrWhiteSpace(workspace) || !Directory.Exists(workspace))
        {
            var missing = new ExtensionsSnapshot(full, false, Array.Empty<McpServer>(), skills, Array.Empty<ExtensionPlugin>(), "工作区目录不存在");
            return new ExtensionsMutationResult(false, missing, missing.Error, string.Empty);
        }

        bool exists;
        try
        {
            exists = File.Exists(full);
        }
        catch (Exception ex)
        {
            var err = new ExtensionsSnapshot(full, false, Array.Empty<McpServer>(), skills, Array.Empty<ExtensionPlugin>(), "无法检查 opencode.json：" + ex.Message);
            return new ExtensionsMutationResult(false, err, err.Error, string.Empty);
        }

        OpenCodeConfigDocument doc;
        if (exists)
        {
            if (!TryReadConfig(full, out string text, out string readError))
            {
                var err = new ExtensionsSnapshot(full, true, Array.Empty<McpServer>(), skills, Array.Empty<ExtensionPlugin>(), readError);
                return new ExtensionsMutationResult(false, err, readError, string.Empty);
            }
            if (!OpenCodeConfigDocument.TryParse(text, out var parsed, out string parseError))
            {
                string message = parseError + "；为避免覆盖已有配置，请先修复文件内容";
                var err = new ExtensionsSnapshot(full, true, Array.Empty<McpServer>(), skills, Array.Empty<ExtensionPlugin>(), parseError);
                return new ExtensionsMutationResult(false, err, message, string.Empty);
            }
            doc = parsed!;
        }
        else
        {
            doc = OpenCodeConfigDocument.CreateNew();
        }

        string applyError = ApplyMutation(doc, mutation);
        if (applyError.Length > 0)
        {
            var err = new ExtensionsSnapshot(full, exists, doc.ReadMcpServers(), skills, doc.ReadPlugins(), applyError);
            return new ExtensionsMutationResult(false, err, applyError, string.Empty);
        }

        string json = doc.ToJson();
        string? writeError = WriteConfigAtomic(full, json, ct);
        if (writeError is not null)
        {
            var current = new ExtensionsSnapshot(full, exists, doc.ReadMcpServers(), skills, doc.ReadPlugins(), writeError);
            return new ExtensionsMutationResult(false, current, writeError, string.Empty);
        }
        var snapshot = new ExtensionsSnapshot(full, true, doc.ReadMcpServers(), skills, doc.ReadPlugins(), string.Empty);
        return new ExtensionsMutationResult(true, snapshot, string.Empty, MutationMessage(mutation));
    }

    static string ApplyMutation(OpenCodeConfigDocument doc, ExtensionsConfigMutation mutation)
    {
        if (mutation is null) return "未知的配置变更";
        return mutation.Kind switch
        {
            ExtensionsMutationKind.AddMcp => doc.AddOrUpdateMcpServer(mutation.Draft),
            ExtensionsMutationKind.ToggleMcp => doc.SetMcpEnabled(mutation.Name, mutation.Enabled),
            ExtensionsMutationKind.RemoveMcp => doc.RemoveMcp(mutation.Name),
            ExtensionsMutationKind.AddPlugin => doc.AddPlugin(mutation.Name),
            ExtensionsMutationKind.TogglePlugin => doc.SetPluginEnabled(mutation.Name, mutation.Enabled),
            ExtensionsMutationKind.RemovePlugin => doc.RemovePlugin(mutation.Name),
            _ => "未知的配置变更",
        };
    }

    static string MutationMessage(ExtensionsConfigMutation mutation) => mutation.Kind switch
    {
        ExtensionsMutationKind.AddMcp => "已保存 MCP 服务器：" + (mutation.Draft?.Name.Trim() ?? mutation.Name),
        ExtensionsMutationKind.ToggleMcp => (mutation.Enabled ? "已启用" : "已禁用") + " MCP：" + mutation.Name,
        ExtensionsMutationKind.RemoveMcp => "已移除 MCP：" + mutation.Name,
        ExtensionsMutationKind.AddPlugin => "已添加插件：" + mutation.Name.Trim(),
        ExtensionsMutationKind.TogglePlugin => (mutation.Enabled ? "已启用" : "已禁用") + " 插件：" + mutation.Name,
        ExtensionsMutationKind.RemovePlugin => "已移除插件：" + mutation.Name,
        _ => "已更新扩展配置",
    };

    static bool TryReadConfig(string fullPath, out string text, out string error)
    {
        text = string.Empty;
        error = string.Empty;
        try
        {
            long length = new FileInfo(fullPath).Length;
            if (length > ExtensionsCatalog.MaxConfigBytes)
            {
                error = "opencode.json 超过 " + WorkspaceFiles.FormatSize(ExtensionsCatalog.MaxConfigBytes) + " 大小上限，未读取";
                return false;
            }
            byte[] bytes = File.ReadAllBytes(fullPath);
            text = WorkspaceFiles.DecodeText(bytes);
            return true;
        }
        catch (FileNotFoundException)
        {
            error = "opencode.json 不存在";
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            error = "工作区目录不存在";
            return false;
        }
        catch (Exception ex)
        {
            error = "读取 opencode.json 失败：" + ex.Message;
            return false;
        }
    }

    static string? WriteConfigAtomic(string fullPath, string content, CancellationToken ct)
    {
        string? parent = Path.GetDirectoryName(fullPath);
        if (parent is null || !Directory.Exists(parent)) return "工作区目录不存在";
        byte[] bytes = ExtUtf8NoBom.GetBytes(content ?? string.Empty);
        if (bytes.Length > ExtensionsCatalog.MaxConfigBytes)
            return "opencode.json 超过 " + WorkspaceFiles.FormatSize(ExtensionsCatalog.MaxConfigBytes) + " 大小上限，未写入";
        string temp = Path.Combine(parent, "." + Path.GetFileName(fullPath) + "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            ct.ThrowIfCancellationRequested();
            using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan))
            {
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temp, fullPath, overwrite: true);
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return "没有权限写入 opencode.json：" + ex.Message;
        }
        catch (IOException ex)
        {
            return "写入 opencode.json 失败：" + ex.Message;
        }
        catch (Exception ex)
        {
            return "写入 opencode.json 失败：" + ex.Message;
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
            }
        }
    }

    // ---------------------------------------------------------------- skills discovery

    static IReadOnlyList<ExtensionSkill> DiscoverSkills(string workspace, CancellationToken ct)
    {
        var list = new List<ExtensionSkill>();
        if (list.Count >= ExtensionsCatalog.MaxSkillFiles) return list;
        try
        {
            if (!string.IsNullOrWhiteSpace(workspace) && Directory.Exists(workspace))
            {
                string wsRoot = Path.GetFullPath(workspace);
                string skillsRoot = Path.Combine(wsRoot, ".opencode", "skills");
                ScanSkillDirs(skillsRoot, wsRoot, "workspace", list, ct);
                string commandsRoot = Path.Combine(wsRoot, ".opencode", "commands");
                ScanCommandFiles(commandsRoot, wsRoot, "workspace", list, ct);
            }
        }
        catch
        {
            // 发现 Skills 失败不影响配置读取
        }
        try
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                string globalRoot = Path.Combine(home, ".config", "opencode");
                ScanSkillDirs(Path.Combine(globalRoot, "skills"), home, "global", list, ct);
                ScanCommandFiles(Path.Combine(globalRoot, "commands"), home, "global", list, ct);
            }
        }
        catch
        {
        }
        return list;
    }

    static string DisplayPathFor(string fullPath, string baseRoot)
    {
        try
        {
            string baseFull = Path.GetFullPath(baseRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string full = Path.GetFullPath(fullPath);
            var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (full.StartsWith(baseFull + Path.DirectorySeparatorChar, cmp))
                return full[(baseFull.Length + 1)..].Replace('\\', '/');
            return full.Replace('\\', '/');
        }
        catch
        {
            return fullPath.Replace('\\', '/');
        }
    }

    static void ScanSkillDirs(string root, string baseRoot, string scope, List<ExtensionSkill> list, CancellationToken ct)
    {
        if (list.Count >= ExtensionsCatalog.MaxSkillFiles) return;
        if (!Directory.Exists(root)) return;
        string[] dirs;
        try
        {
            dirs = Directory.GetDirectories(root);
        }
        catch
        {
            return;
        }
        Array.Sort(dirs, StringComparer.OrdinalIgnoreCase);
        foreach (string dir in dirs)
        {
            ct.ThrowIfCancellationRequested();
            if (list.Count >= ExtensionsCatalog.MaxSkillFiles) return;
            try
            {
                string file = Path.Combine(dir, "SKILL.md");
                if (!File.Exists(file)) continue;
                long length = new FileInfo(file).Length;
                if (length <= 0 || length > ExtensionsCatalog.MaxSkillBytes) continue;
                string text = WorkspaceFiles.DecodeText(File.ReadAllBytes(file));
                string display = DisplayPathFor(file, baseRoot);
                list.Add(ExtensionsCatalog.ParseSkillMarkdown(display, text, scope));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 单个 Skill 读取失败忽略
            }
        }
    }

    static void ScanCommandFiles(string root, string baseRoot, string scope, List<ExtensionSkill> list, CancellationToken ct)
    {
        if (list.Count >= ExtensionsCatalog.MaxSkillFiles) return;
        if (!Directory.Exists(root)) return;
        string[] files;
        try
        {
            files = Directory.GetFiles(root, "*.md");
        }
        catch
        {
            return;
        }
        Array.Sort(files, StringComparer.OrdinalIgnoreCase);
        foreach (string file in files)
        {
            ct.ThrowIfCancellationRequested();
            if (list.Count >= ExtensionsCatalog.MaxSkillFiles) return;
            try
            {
                long length = new FileInfo(file).Length;
                if (length <= 0 || length > ExtensionsCatalog.MaxSkillBytes) continue;
                string text = WorkspaceFiles.DecodeText(File.ReadAllBytes(file));
                string display = DisplayPathFor(file, baseRoot);
                list.Add(ExtensionsCatalog.ParseSkillMarkdown(display, text, scope));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 单个 Command 读取失败忽略
            }
        }
    }
}
