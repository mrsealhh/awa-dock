using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace AwaDock.Core;

/// <summary>
/// 工作区文件操作（新建 / 重命名 / 删除）的纯校验逻辑，以及基于内容版本的保存冲突检测。
/// 不依赖 UI / 进程，Desktop 与 Browser / 演示宿主共用，NativeAOT 安全。
/// </summary>
public static class WorkspaceOperations
{
    /// <summary>工作区相对路径最大长度（展示路径字符数）。</summary>
    public const int MaxPathLength = 240;

    /// <summary>单级文件 / 目录名称最大长度。</summary>
    public const int MaxSegmentLength = 120;

    static readonly char[] InvalidNameChars = ['<', '>', ':', '"', '|', '?', '*'];

    static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>
    /// 校验待新建文件的相对路径：在 <see cref="WorkspaceFiles.ValidateEditablePath"/> 的基础上，
    /// 进一步拒绝控制字符、非法字符、保留设备名、首尾空格 / 结尾句点与超长名称。
    /// 返回空字符串表示通过，否则返回可直接展示的错误信息。
    /// </summary>
    public static string ValidateNewFilePath(string? workspace, string? relativePath, out string displayPath, out string fullPath)
    {
        displayPath = WorkspaceFiles.ToDisplayPath(relativePath);
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath)) return "文件路径不能为空";

        // 先在原始路径上做结构判断：结构合法时先给出具体的名称错误（保留名 / 非法字符 / 过长等），
        // 避免 Windows 上 Path.GetFullPath 对保留设备名提前失败而只得到笼统的「无效路径」。
        string raw = relativePath.Trim();
        bool structureOk = true;
        if (raw.IndexOf('\0') >= 0) structureOk = false;
        if (structureOk && (raw.StartsWith('/') || raw.StartsWith('\\') || Path.IsPathRooted(raw))) structureOk = false;
        if (structureOk && raw.Length >= 2 && raw[1] == ':') structureOk = false;
        if (structureOk)
        {
            foreach (string seg in raw.Replace('\\', '/').Split('/'))
            {
                if (seg.Length == 0 || seg == "." || seg == "..")
                {
                    structureOk = false;
                    break;
                }
            }
        }
        if (structureOk)
        {
            // 展示路径使用未裁剪空格的原始相对路径，才能识别首尾空格。
            string shown = (relativePath ?? string.Empty).Replace('\\', '/').Trim('/');
            string nameError = ValidateFileNameSegments(shown);
            if (nameError.Length > 0)
            {
                displayPath = WorkspaceFiles.ToDisplayPath(relativePath);
                return nameError;
            }
            displayPath = shown;
        }

        string error = WorkspaceFiles.ValidateEditablePath(workspace, relativePath, out displayPath, out fullPath);
        if (error.Length > 0)
        {
            fullPath = string.Empty;
            return error;
        }
        string finalNameError = ValidateFileNameSegments(displayPath);
        if (finalNameError.Length > 0)
        {
            fullPath = string.Empty;
            return finalNameError;
        }
        return string.Empty;
    }

    /// <summary>校验展示路径的每一级名称（非法字符 / 保留名 / 长度 / 控制字符）。</summary>
    public static string ValidateFileNameSegments(string? displayPath)
    {
        string path = WorkspaceFiles.ToDisplayPath(displayPath);
        if (path.Length == 0) return "无效的文件路径";
        if (path.Length > MaxPathLength) return "路径过长，最多 " + MaxPathLength.ToString(CultureInfo.InvariantCulture) + " 个字符";
        string[] segments = path.Split('/');
        foreach (string segment in segments)
        {
            if (segment.Length == 0) return "无效的文件路径";
            if (segment.Length > MaxSegmentLength)
                return "名称过长，最多 " + MaxSegmentLength.ToString(CultureInfo.InvariantCulture) + " 个字符";
            if (segment != segment.Trim()) return "名称不能以空格开头或结尾";
            for (int i = 0; i < segment.Length; i++)
            {
                char ch = segment[i];
                if (char.IsControl(ch)) return "名称不能包含控制字符";
                if (Array.IndexOf(InvalidNameChars, ch) >= 0) return "名称包含非法字符：" + ch;
            }
            if (segment.EndsWith(".", StringComparison.Ordinal)) return "名称不能以句点结尾";
            string stem = segment;
            int dot = stem.IndexOf('.');
            if (dot >= 0) stem = stem[..dot];
            if (ReservedDeviceNames.Contains(stem.TrimEnd())) return "名称是系统保留名称：" + segment;
        }
        return string.Empty;
    }

    /// <summary>
    /// 校验重命名：旧路径必须是可写入的工作区文件路径，新路径需通过新建文件校验，且不能与旧路径相同。
    /// 是否覆盖已存在的目标由宿主在文件系统 / 内存存储层拒绝。
    /// </summary>
    public static string ValidateRenamePath(
        string? workspace,
        string? oldPath,
        string? newPath,
        out string oldDisplay,
        out string newDisplay,
        out string oldFull,
        out string newFull)
    {
        oldDisplay = WorkspaceFiles.ToDisplayPath(oldPath);
        newDisplay = WorkspaceFiles.ToDisplayPath(newPath);
        oldFull = string.Empty;
        newFull = string.Empty;

        string oldError = WorkspaceFiles.ValidateEditablePath(workspace, oldPath, out oldDisplay, out oldFull);
        if (oldError.Length > 0)
        {
            oldFull = string.Empty;
            return oldError;
        }
        string newError = ValidateNewFilePath(workspace, newPath, out newDisplay, out newFull);
        if (newError.Length > 0)
        {
            newFull = string.Empty;
            return newError;
        }
        if (string.Equals(oldDisplay, newDisplay, StringComparison.OrdinalIgnoreCase))
            return "新旧路径相同";
        return string.Empty;
    }

    /// <summary>校验删除路径：只允许工作区内的可写文件相对路径（忽略目录同样拒绝）。</summary>
    public static string ValidateDeletePath(string? workspace, string? relativePath, out string displayPath, out string fullPath) =>
        WorkspaceFiles.ValidateEditablePath(workspace, relativePath, out displayPath, out fullPath);

    /// <summary>展示路径中是否包含被忽略目录（如 .git / bin / obj / node_modules）。</summary>
    public static bool IsIgnoredPath(string? displayPath)
    {
        string path = WorkspaceFiles.ToDisplayPath(displayPath);
        if (path.Length == 0) return false;
        foreach (string segment in path.Split('/'))
        {
            if (WorkspaceFiles.IsIgnoredDirectory(segment)) return true;
        }
        return false;
    }

    /// <summary>判断路径是否位于指定目录内（含自身）；folder 为空表示工作区根目录，匹配任意路径。</summary>
    public static bool IsPathWithinOrEqual(string? path, string? folder)
    {
        string p = WorkspaceFiles.ToDisplayPath(path);
        string f = WorkspaceFiles.ToDisplayPath(folder);
        if (f.Length == 0) return p.Length > 0;
        if (p.Length == 0) return false;
        if (string.Equals(p, f, StringComparison.OrdinalIgnoreCase)) return true;
        return p.Length > f.Length && p.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>把路径前缀从 oldPrefix 替换为 newPrefix（用于目录重命名后批量更新子路径）。</summary>
    public static string ReplacePathPrefix(string? path, string? oldPrefix, string? newPrefix)
    {
        string p = WorkspaceFiles.ToDisplayPath(path);
        string oldP = WorkspaceFiles.ToDisplayPath(oldPrefix);
        string newP = WorkspaceFiles.ToDisplayPath(newPrefix);
        if (oldP.Length == 0) return p;
        if (string.Equals(p, oldP, StringComparison.OrdinalIgnoreCase)) return newP;
        if (IsPathWithinOrEqual(p, oldP)) return newP + p[oldP.Length..];
        return p;
    }

    /// <summary>返回展示路径的父目录；顶层文件 / 目录返回空字符串（工作区根目录）。</summary>
    public static string ParentDisplayPath(string? displayPath)
    {
        string p = WorkspaceFiles.ToDisplayPath(displayPath);
        int slash = p.LastIndexOf('/');
        return slash > 0 ? p[..slash] : string.Empty;
    }

    /// <summary>
    /// 校验新建 / 重命名目标目录路径：在新建文件路径校验（穿越 / 保留名 / 非法字符 / ADS / 超长）
    /// 基础上，拒绝位于被忽略目录内或本身为被忽略目录名。
    /// </summary>
    public static string ValidateNewFolderPath(string? workspace, string? relativePath, out string displayPath, out string fullPath)
    {
        string error = ValidateNewFilePath(workspace, relativePath, out displayPath, out fullPath);
        if (error.Length > 0)
        {
            fullPath = string.Empty;
            return error;
        }
        if (IsIgnoredPath(displayPath))
        {
            fullPath = string.Empty;
            return "不允许操作被忽略的目录：" + displayPath;
        }
        return string.Empty;
    }

    /// <summary>校验文件夹重命名 / 移动：旧、新路径都必须是合法文件夹路径，且不能移动进自身子目录。</summary>
    public static string ValidateFolderRenamePath(
        string? workspace,
        string? oldPath,
        string? newPath,
        out string oldDisplay,
        out string newDisplay,
        out string oldFull,
        out string newFull)
    {
        oldDisplay = WorkspaceFiles.ToDisplayPath(oldPath);
        newDisplay = WorkspaceFiles.ToDisplayPath(newPath);
        oldFull = string.Empty;
        newFull = string.Empty;
        if (string.IsNullOrWhiteSpace(oldPath)) return "文件夹路径不能为空";
        if (string.IsNullOrWhiteSpace(newPath)) return "文件夹路径不能为空";
        string oldError = ValidateNewFolderPath(workspace, oldPath, out oldDisplay, out oldFull);
        if (oldError.Length > 0)
        {
            oldFull = string.Empty;
            return oldError;
        }
        string newError = ValidateNewFolderPath(workspace, newPath, out newDisplay, out newFull);
        if (newError.Length > 0)
        {
            newFull = string.Empty;
            return newError;
        }
        if (string.Equals(oldDisplay, newDisplay, StringComparison.OrdinalIgnoreCase))
        {
            oldFull = string.Empty;
            newFull = string.Empty;
            return "新旧路径相同";
        }
        if (IsPathWithinOrEqual(newDisplay, oldDisplay))
        {
            oldFull = string.Empty;
            newFull = string.Empty;
            return "不能把文件夹移动到自身内部";
        }
        return string.Empty;
    }

    /// <summary>校验删除文件夹路径：只允许工作区内的相对路径，拒绝越界、忽略目录与根目录。</summary>
    public static string ValidateDeleteFolderPath(string? workspace, string? relativePath, out string displayPath, out string fullPath)
    {
        string error = ValidateDeletePath(workspace, relativePath, out displayPath, out fullPath);
        if (error.Length > 0)
        {
            fullPath = string.Empty;
            return error;
        }
        if (IsIgnoredPath(displayPath))
        {
            fullPath = string.Empty;
            return "不允许删除被忽略的目录：" + displayPath;
        }
        return string.Empty;
    }

    /// <summary>
    /// 校验移动工作区文件到目标目录：文件路径与目标目录都必须在工作区内且不含忽略目录 / 穿越；
    /// targetFolder 为空表示工作区根目录。
    /// </summary>
    public static string ValidateMoveFilePath(
        string? workspace,
        string? relativePath,
        string? targetFolder,
        out string fileDisplay,
        out string folderDisplay,
        out string fileFull,
        out string destinationFull)
    {
        fileDisplay = WorkspaceFiles.ToDisplayPath(relativePath);
        folderDisplay = WorkspaceFiles.ToDisplayPath(targetFolder);
        fileFull = string.Empty;
        destinationFull = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath)) return "文件路径不能为空";
        string fileError = ValidateDeletePath(workspace, relativePath, out fileDisplay, out fileFull);
        if (fileError.Length > 0)
        {
            fileFull = string.Empty;
            return fileError;
        }
        string folderFull;
        if (folderDisplay.Length == 0)
        {
            try
            {
                folderFull = Path.GetFullPath(workspace!);
            }
            catch
            {
                return "无效的文件路径";
            }
        }
        else
        {
            string folderError = ValidateNewFolderPath(workspace, folderDisplay, out folderDisplay, out folderFull);
            if (folderError.Length > 0)
            {
                fileFull = string.Empty;
                return folderError;
            }
            // 目标目录与文件当前父目录相同：无意义移动，直接拒绝并保持状态不变。
            if (string.Equals(ParentDisplayPath(fileDisplay), folderDisplay, StringComparison.OrdinalIgnoreCase))
            {
                fileFull = string.Empty;
                return "文件已经在目标目录中";
            }
        }
        string fileName = fileDisplay.Contains('/') ? fileDisplay[(fileDisplay.LastIndexOf('/') + 1)..] : fileDisplay;
        string destDisplay = folderDisplay.Length == 0 ? fileName : folderDisplay + "/" + fileName;
        string? normalizedDest = WorkspaceFiles.NormalizeWorkspacePath(workspace, destDisplay);
        if (normalizedDest is null)
        {
            fileFull = string.Empty;
            return "无效的文件路径";
        }
        destinationFull = normalizedDest;
        return string.Empty;
    }

    /// <summary>计算文件夹移动到目标目录后的展示路径（targetFolder 为空表示工作区根目录）。</summary>
    public static string FolderMoveDestination(string? sourceFolder, string? targetFolder)
    {
        string source = WorkspaceFiles.ToDisplayPath(sourceFolder);
        string target = WorkspaceFiles.ToDisplayPath(targetFolder);
        if (source.Length == 0) return string.Empty;
        string name = source.Contains('/') ? source[(source.LastIndexOf('/') + 1)..] : source;
        if (name.Length == 0) return string.Empty;
        return target.Length == 0 ? name : target + "/" + name;
    }

    /// <summary>
    /// 校验移动工作区文件夹到目标目录：源目录与目标目录都必须在工作区内，拒绝越界、忽略目录、
    /// 保留名 / 非法字符 / ADS；拒绝移动到自身、自身后代或已经所在目录。
    /// targetFolder 为空表示工作区根目录。
    /// </summary>
    public static string ValidateMoveFolderPath(
        string? workspace,
        string? relativePath,
        string? targetFolder,
        out string folderDisplay,
        out string targetFolderDisplay,
        out string folderFull,
        out string destinationDisplay,
        out string destinationFull)
    {
        folderDisplay = WorkspaceFiles.ToDisplayPath(relativePath);
        targetFolderDisplay = WorkspaceFiles.ToDisplayPath(targetFolder);
        folderFull = string.Empty;
        destinationDisplay = string.Empty;
        destinationFull = string.Empty;
        if (string.IsNullOrWhiteSpace(relativePath)) return "文件夹路径不能为空";

        string sourceError = ValidateNewFolderPath(workspace, relativePath, out folderDisplay, out folderFull);
        if (sourceError.Length > 0)
        {
            folderFull = string.Empty;
            return sourceError;
        }

        if (string.IsNullOrWhiteSpace(targetFolder))
        {
            targetFolderDisplay = string.Empty;
            string root;
            try
            {
                root = Path.GetFullPath(workspace!);
            }
            catch
            {
                folderFull = string.Empty;
                return "无效的文件路径";
            }
            if (root.Length == 0)
            {
                folderFull = string.Empty;
                return "无效的文件路径";
            }
        }
        else
        {
            string targetError = ValidateNewFolderPath(workspace, targetFolder, out targetFolderDisplay, out string targetFull);
            if (targetError.Length > 0)
            {
                folderFull = string.Empty;
                return targetError;
            }
            if (targetFull.Length == 0)
            {
                folderFull = string.Empty;
                return "无效的文件路径";
            }
        }

        if (string.Equals(ParentDisplayPath(folderDisplay), targetFolderDisplay, StringComparison.OrdinalIgnoreCase))
        {
            folderFull = string.Empty;
            return "文件夹已经在目标目录中";
        }
        if (IsPathWithinOrEqual(targetFolderDisplay, folderDisplay))
        {
            folderFull = string.Empty;
            return "不能把文件夹移动到自身内部";
        }

        destinationDisplay = FolderMoveDestination(folderDisplay, targetFolderDisplay);
        if (destinationDisplay.Length == 0)
        {
            folderFull = string.Empty;
            return "无效的文件路径";
        }
        string destError = ValidateNewFolderPath(workspace, destinationDisplay, out destinationDisplay, out destinationFull);
        if (destError.Length > 0)
        {
            folderFull = string.Empty;
            destinationDisplay = string.Empty;
            destinationFull = string.Empty;
            return destError;
        }
        if (string.Equals(folderDisplay, destinationDisplay, StringComparison.OrdinalIgnoreCase))
        {
            folderFull = string.Empty;
            destinationDisplay = string.Empty;
            destinationFull = string.Empty;
            return "新旧路径相同";
        }
        return string.Empty;
    }

    /// <summary>路径本身是否为符号链接 / 目录联接 / 其他重解析点。</summary>
    public static bool IsReparsePoint(string? path)
    {
        if (string.IsNullOrEmpty(path)) return false;
        try
        {
            return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 检查工作区内部路径（含目标本身与所有已存在的父级目录，不含工作区根目录）是否存在重解析点，
    /// 防止通过符号链接或目录联接近似越界写入。返回空字符串表示安全。
    /// </summary>
    public static string ValidateNoReparsePoints(string? workspace, string? fullPath)
    {
        if (string.IsNullOrWhiteSpace(workspace) || string.IsNullOrWhiteSpace(fullPath)) return "无效的文件路径";
        string root;
        string full;
        try
        {
            root = Path.GetFullPath(workspace);
            full = Path.GetFullPath(fullPath);
        }
        catch
        {
            return "无效的文件路径";
        }
        char sep = Path.DirectorySeparatorChar;
        string rootWithSep = root.EndsWith(sep) || root.EndsWith(Path.AltDirectorySeparatorChar) ? root : root + sep;
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(rootWithSep, cmp)) return "无效的文件路径";

        var chain = new List<string>();
        string? current = full;
        while (current is not null && current.Length > rootWithSep.Length && current.StartsWith(rootWithSep, cmp))
        {
            chain.Add(current);
            current = Path.GetDirectoryName(current);
        }
        for (int i = chain.Count - 1; i >= 0; i--)
        {
            string segment = chain[i];
            if (!File.Exists(segment) && !Directory.Exists(segment)) continue;
            if (IsReparsePoint(segment))
                return "路径包含符号链接或重解析点，无法安全操作";
        }
        return string.Empty;
    }

    /// <summary>比较两个内容版本号是否一致（大小写敏感的 16 位十六进制；空版本永不相等）。</summary>
    public static bool IsSameVersion(string? left, string? right) =>
        !string.IsNullOrEmpty(left) && string.Equals(left, right, StringComparison.Ordinal);

    /// <summary>
    /// 判断保存时是否发生过期冲突：期望版本为空时只要磁盘已存在文件即冲突；
    /// 期望版本非空时，磁盘文件被删除或版本号不一致均视为冲突。
    /// </summary>
    public static bool HasConflict(string? expectedVersion, string? diskVersion, bool diskExists)
    {
        if (string.IsNullOrEmpty(expectedVersion)) return diskExists;
        if (!diskExists) return true;
        return !IsSameVersion(expectedVersion, diskVersion);
    }

    /// <summary>
    /// 为重复文件名生成不冲突的副本路径：<c>notes.md</c> → <c>notes copy.md</c> → <c>notes copy 2.md</c>。
    /// <paramref name="existingPaths"/> 为空时返回第一候选 <c>notes copy.md</c>。
    /// </summary>
    public static string SuggestCopyPath(string? relativePath, IEnumerable<string>? existingPaths = null)
    {
        string display = WorkspaceFiles.ToDisplayPath(relativePath);
        if (display.Length == 0) return string.Empty;

        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (existingPaths is not null)
        {
            foreach (string p in existingPaths)
            {
                string normalized = WorkspaceFiles.ToDisplayPath(p);
                if (normalized.Length > 0) existing.Add(normalized);
            }
        }

        int slash = display.LastIndexOf('/');
        string dir = slash >= 0 ? display[..(slash + 1)] : string.Empty;
        string name = slash >= 0 ? display[(slash + 1)..] : display;
        string stem = name;
        string ext = string.Empty;
        int dot = name.LastIndexOf('.');
        if (dot > 0)
        {
            stem = name[..dot];
            ext = name[dot..];
        }

        string candidate = dir + stem + " copy" + ext;
        for (int i = 2; existing.Contains(candidate) && i <= 999; i++)
            candidate = dir + stem + " copy " + i.ToString(CultureInfo.InvariantCulture) + ext;
        return candidate;
    }
}
