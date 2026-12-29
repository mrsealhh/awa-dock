using System;
using System.Collections.Generic;

namespace AwaDock.Core;

/// <summary>目录树中的一个可见行（目录或文件），Depth 从 0 开始表示顶层。</summary>
public sealed record WorkspaceFileTreeRow(
    string RelativePath,
    string Name,
    bool IsDirectory,
    int Depth,
    bool IsExpanded,
    bool HasChildren,
    int ChildCount,
    long SizeBytes,
    string? Language);

/// <summary>目录树节点：目录节点的 Children 已按「目录优先、名称排序」排好。</summary>
public sealed record WorkspaceFileTreeNode(
    string RelativePath,
    string Name,
    bool IsDirectory,
    IReadOnlyList<WorkspaceFileTreeNode> Children,
    long SizeBytes,
    string? Language)
{
    public bool HasChildren => Children.Count > 0;
    public int ChildCount => Children.Count;
}

/// <summary>
/// 工作区文件目录树的纯逻辑：从扁平 <see cref="WorkspaceFileEntry"/> 列表构建根节点 + 目录 / 文件节点，
/// 支持搜索过滤（自动保留命中文件的父目录并展开）、展开 / 折叠集合与可见行展开，带最大节点 / 深度保护。
/// 不依赖 UI / 文件系统，Desktop / Browser / 演示宿主与测试共用。
/// </summary>
public sealed class WorkspaceFileTree
{
    public const int DefaultMaxNodes = 4000;
    public const int DefaultMaxDepth = 32;

    sealed class Builder
    {
        public string Path = string.Empty;
        public string Name = string.Empty;
        public bool IsDirectory;
        public bool ExplicitDirectory;
        public bool IsFile;
        public long SizeBytes;
        public string? Language;
        public Builder? Parent;
        public readonly Dictionary<string, Builder> Children = new(StringComparer.OrdinalIgnoreCase);
    }

    WorkspaceFileTree(
        WorkspaceFileTreeNode root,
        IReadOnlyList<string> allDirectoryPaths,
        bool isFiltered,
        bool truncated,
        int totalNodes,
        int fileCount,
        int directoryCount)
    {
        Root = root;
        AllDirectoryPaths = allDirectoryPaths;
        IsFiltered = isFiltered;
        Truncated = truncated;
        TotalNodes = totalNodes;
        FileCount = fileCount;
        DirectoryCount = directoryCount;
    }

    public WorkspaceFileTreeNode Root { get; }
    public IReadOnlyList<string> AllDirectoryPaths { get; }
    public bool IsFiltered { get; }
    public bool Truncated { get; }
    public int TotalNodes { get; }
    public int FileCount { get; }
    public int DirectoryCount { get; }

    /// <summary>
    /// 从扁平文件项构建目录树。<paramref name="filter"/> 非空时只保留路径包含关键字的文件
    /// 及其父目录（目录路径命中时保留该目录下全部文件），且所有保留目录视为展开。
    /// </summary>
    public static WorkspaceFileTree Build(
        IReadOnlyList<WorkspaceFileEntry>? entries,
        string? filter = null,
        int maxNodes = DefaultMaxNodes,
        int maxDepth = DefaultMaxDepth)
    {
        if (maxNodes < 1) maxNodes = 1;
        if (maxDepth < 1) maxDepth = 1;
        string query = (filter ?? string.Empty).Trim();

        var root = new Builder { IsDirectory = true, ExplicitDirectory = true };
        bool truncated = false;
        int nodeCount = 0;

        if (entries is not null)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                var entry = entries[i];
                if (entry is null) continue;
                string display = WorkspaceFiles.ToDisplayPath(entry.RelativePath);
                if (display.Length == 0) continue;
                string[] segments = display.Split('/');
                if (segments.Length == 0 || segments.Length > maxDepth)
                {
                    truncated = true;
                    continue;
                }
                bool valid = true;
                for (int s = 0; s < segments.Length; s++)
                {
                    string seg = segments[s];
                    if (seg.Length == 0 || seg == "." || seg == "..")
                    {
                        valid = false;
                        break;
                    }
                }
                if (!valid) continue;

                var parent = root;
                bool stopped = false;
                for (int s = 0; s < segments.Length; s++)
                {
                    string segment = segments[s];
                    bool last = s == segments.Length - 1;
                    bool isDir = !last || entry.IsDirectory;
                    if (!parent.Children.TryGetValue(segment, out var child))
                    {
                        if (nodeCount >= maxNodes)
                        {
                            truncated = true;
                            stopped = true;
                            break;
                        }
                        string rel = s == 0 ? segment : parent.Path + "/" + segment;
                        child = new Builder
                        {
                            Path = rel,
                            Name = segment,
                            IsDirectory = isDir,
                            Parent = parent,
                        };
                        if (isDir) child.ExplicitDirectory = last && entry.IsDirectory;
                        parent.Children[segment] = child;
                        nodeCount++;
                    }
                    else if (last)
                    {
                        if (entry.IsDirectory)
                        {
                            child.IsDirectory = true;
                            child.ExplicitDirectory = true;
                        }
                        else if (child.IsDirectory)
                        {
                            // 同路径既是目录又是文件时忽略文件项，避免破坏树结构。
                            stopped = true;
                            break;
                        }
                    }
                    else if (!child.IsDirectory)
                    {
                        // 已有同名文件却需要作为父目录：忽略该条目。
                        stopped = true;
                        break;
                    }
                    parent = child;
                }
                if (stopped) continue;
                if (!entry.IsDirectory && !parent.IsDirectory)
                {
                    parent.IsFile = true;
                    parent.SizeBytes = entry.SizeBytes;
                    parent.Language = string.IsNullOrWhiteSpace(entry.Language)
                        ? WorkspaceFiles.LanguageFor(display)
                        : entry.Language;
                }
            }
        }

        // 清理仅作为中间路径但没有任何文件/显式目录的节点（例如条目因截断被丢弃时）不会出现，
        // 因为节点只在遍历条目时创建；这里只处理同名文件与目录冲突后可能留下的空目录标记。
        PruneEmpty(root);

        bool isFiltered = query.Length > 0;
        WorkspaceFileTreeNode rootNode;
        if (isFiltered)
        {
            var filtered = FilterNode(root, query, isRoot: true);
            rootNode = filtered is null
                ? new WorkspaceFileTreeNode(string.Empty, string.Empty, true, Array.Empty<WorkspaceFileTreeNode>(), 0, null)
                : ConvertNode(filtered);
        }
        else
        {
            rootNode = ConvertNode(root);
        }

        var dirs = new List<string>();
        int files = 0;
        int dirCount = 0;
        Collect(rootNode, dirs, ref files, ref dirCount);
        return new WorkspaceFileTree(rootNode, dirs, isFiltered, truncated, files + dirCount, files, dirCount);
    }

    static void PruneEmpty(Builder node)
    {
        if (node.Children.Count == 0) return;
        var remove = new List<string>();
        foreach (var kv in node.Children)
        {
            var child = kv.Value;
            PruneEmpty(child);
            if (!child.IsFile && !child.ExplicitDirectory && child.Children.Count == 0)
                remove.Add(kv.Key);
        }
        foreach (string key in remove) node.Children.Remove(key);
    }

    static Builder? FilterNode(Builder node, string query, bool isRoot)
    {
        if (!node.IsDirectory)
        {
            bool match = node.Path.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
            return match ? node : null;
        }
        bool selfMatch = !isRoot && node.Path.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        if (selfMatch)
            return node;
        var kept = new Builder
        {
            Path = node.Path,
            Name = node.Name,
            IsDirectory = true,
            ExplicitDirectory = node.ExplicitDirectory,
            Parent = node.Parent,
        };
        foreach (var kv in node.Children)
        {
            var child = kv.Value;
            var filtered = FilterNode(child, query, isRoot: false);
            if (filtered is not null)
                kept.Children[kv.Key] = filtered;
        }
        if (kept.Children.Count == 0)
        {
            if (node.ExplicitDirectory && node.Path.Length > 0 && node.Path.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                return kept;
            return null;
        }
        return kept;
    }

    static WorkspaceFileTreeNode ConvertNode(Builder node)
    {
        var children = new List<WorkspaceFileTreeNode>(node.Children.Count);
        foreach (var child in node.Children.Values)
        {
            if (!child.IsDirectory && !child.IsFile) continue;
            children.Add(ConvertNode(child));
        }
        SortNodes(children);
        return new WorkspaceFileTreeNode(
            node.Path,
            node.Name,
            node.IsDirectory,
            children,
            node.SizeBytes,
            node.IsDirectory ? null : node.Language);
    }

    static void SortNodes(List<WorkspaceFileTreeNode> nodes)
    {
        nodes.Sort((a, b) =>
        {
            if (a.IsDirectory != b.IsDirectory) return a.IsDirectory ? -1 : 1;
            int c = string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            if (c != 0) return c;
            return string.CompareOrdinal(a.Name, b.Name);
        });
    }

    static void Collect(WorkspaceFileTreeNode node, List<string> dirs, ref int files, ref int dirCount)
    {
        for (int i = 0; i < node.Children.Count; i++)
        {
            var child = node.Children[i];
            if (child.IsDirectory)
            {
                dirCount++;
                if (child.RelativePath.Length > 0) dirs.Add(child.RelativePath);
                Collect(child, dirs, ref files, ref dirCount);
            }
            else
            {
                files++;
            }
        }
    }

    /// <summary>
    /// 展开为可见行列表：目录行带 depth / 是否展开 / 子项数量；折叠目录的子节点不输出。
    /// 过滤模式下所有目录自动展开（命中路径的父目录可见）。
    /// </summary>
    public IReadOnlyList<WorkspaceFileTreeRow> GetVisibleRows(IEnumerable<string>? expandedFolders)
    {
        var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (expandedFolders is not null)
        {
            foreach (string folder in expandedFolders)
            {
                if (!string.IsNullOrWhiteSpace(folder)) expanded.Add(WorkspaceFiles.ToDisplayPath(folder));
            }
        }
        var rows = new List<WorkspaceFileTreeRow>(TotalNodes);
        AppendRows(Root, 0, expanded, rows);
        return rows;
    }

    void AppendRows(WorkspaceFileTreeNode parent, int depth, HashSet<string> expanded, List<WorkspaceFileTreeRow> rows)
    {
        for (int i = 0; i < parent.Children.Count; i++)
        {
            var child = parent.Children[i];
            bool isExpanded = child.IsDirectory && (IsFiltered || expanded.Contains(child.RelativePath));
            rows.Add(new WorkspaceFileTreeRow(
                child.RelativePath,
                child.Name,
                child.IsDirectory,
                depth,
                isExpanded,
                child.Children.Count > 0,
                child.Children.Count,
                child.SizeBytes,
                child.Language));
            if (child.IsDirectory && isExpanded && child.Children.Count > 0)
                AppendRows(child, depth + 1, expanded, rows);
        }
    }

    /// <summary>从原始文件项推导所有目录路径（去重、按路径排序），供展开/折叠全部与状态维护使用。</summary>
    public static IReadOnlyList<string> CollectDirectoryPaths(IReadOnlyList<WorkspaceFileEntry>? entries)
    {
        var tree = Build(entries, filter: null);
        return tree.AllDirectoryPaths;
    }
}
