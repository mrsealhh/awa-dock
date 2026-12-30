using System;
using System.Collections.Generic;
using System.Threading;
using AwaDock.Core;

namespace AwaDock.Stores;

/// <summary>
/// 工作区目录树 / 可见行缓存（v2.8 文件面板性能）：
/// 树按文件列表引用 + 归一化筛选词缓存，可见行再按展开集合快照缓存；
/// 同一输入重复调用返回同一个缓存实例，避免渲染 / 拖拽指针移动 / 筛选输入时反复建树。
/// </summary>
public sealed partial class AppStore
{
    readonly object _fileTreeCacheLock = new();
    IReadOnlyList<WorkspaceFileEntry>? _fileTreeAllEntries;
    WorkspaceFileTree? _fileTreeAll;
    IReadOnlyList<WorkspaceFileEntry>? _fileTreeFilteredEntries;
    string _fileTreeFilteredFilter = "\0";
    WorkspaceFileTree? _fileTreeFiltered;
    WorkspaceFileTree? _fileRowsTree;
    string[]? _fileRowsExpandedKey;
    IReadOnlyList<WorkspaceFileTreeRow>? _fileRows;
    int _fileTreeBuildCount;
    int _fileVisibleRowsBuildCount;

    /// <summary>目录树实际构建次数（缓存未命中才递增），供测试断言缓存命中与失效。</summary>
    public int FileTreeBuildCount => Volatile.Read(ref _fileTreeBuildCount);

    /// <summary>可见行列表实际生成次数（树或展开集合变化才递增），供测试断言拖拽 / 重绘不重建。</summary>
    public int FileVisibleRowsBuildCount => Volatile.Read(ref _fileVisibleRowsBuildCount);

    /// <summary>按当前文件列表构建目录树（可带筛选关键字；过滤时命中路径的父目录自动展开）。</summary>
    public WorkspaceFileTree BuildFileTree(string? filter = null)
    {
        var entries = WorkspaceFiles.Value;
        string query = NormalizeFileTreeFilter(filter);
        lock (_fileTreeCacheLock)
        {
            return GetOrBuildTreeLocked(entries, query);
        }
    }

    /// <summary>返回当前目录树的可见行（目录 + 文件），供 FilesPanel 渲染。</summary>
    public IReadOnlyList<WorkspaceFileTreeRow> GetVisibleFileRows(string? filter = null)
    {
        // 读取公开 State，确保渲染阶段订阅文件列表 / 展开集合变化并能触发重绘。
        var entries = WorkspaceFiles.Value;
        var expanded = ExpandedFolders.Value;
        string query = NormalizeFileTreeFilter(filter);
        string[] expandedKey = SnapshotExpandedFolders(expanded);
        lock (_fileTreeCacheLock)
        {
            var tree = GetOrBuildTreeLocked(entries, query);
            if (_fileRows is not null && ReferenceEquals(_fileRowsTree, tree) && ExpandedKeyEquals(_fileRowsExpandedKey, expandedKey))
                return _fileRows;
            var rows = tree.GetVisibleRows(expanded);
            _fileRowsTree = tree;
            _fileRowsExpandedKey = expandedKey;
            _fileRows = rows;
            Interlocked.Increment(ref _fileVisibleRowsBuildCount);
            return rows;
        }
    }

    /// <summary>清空目录树与可见行缓存（文件列表刷新 / 工作区切换 / 重置时调用）。</summary>
    public void InvalidateFileTreeCache()
    {
        lock (_fileTreeCacheLock)
        {
            _fileTreeAllEntries = null;
            _fileTreeAll = null;
            _fileTreeFilteredEntries = null;
            _fileTreeFilteredFilter = "\0";
            _fileTreeFiltered = null;
            _fileRowsTree = null;
            _fileRowsExpandedKey = null;
            _fileRows = null;
        }
    }

    WorkspaceFileTree GetOrBuildTreeLocked(IReadOnlyList<WorkspaceFileEntry> entries, string query)
    {
        if (query.Length == 0)
        {
            if (_fileTreeAll is not null && ReferenceEquals(_fileTreeAllEntries, entries))
                return _fileTreeAll;
            var built = WorkspaceFileTree.Build(entries, filter: null);
            _fileTreeAllEntries = entries;
            _fileTreeAll = built;
            Interlocked.Increment(ref _fileTreeBuildCount);
            return built;
        }

        if (_fileTreeFiltered is not null
            && ReferenceEquals(_fileTreeFilteredEntries, entries)
            && string.Equals(_fileTreeFilteredFilter, query, StringComparison.Ordinal))
            return _fileTreeFiltered;

        var filtered = WorkspaceFileTree.Build(entries, query);
        _fileTreeFilteredEntries = entries;
        _fileTreeFilteredFilter = query;
        _fileTreeFiltered = filtered;
        Interlocked.Increment(ref _fileTreeBuildCount);
        return filtered;
    }

    static string NormalizeFileTreeFilter(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return string.Empty;
        return filter.Trim();
    }

    static string[] SnapshotExpandedFolders(IReadOnlyList<string>? expanded)
    {
        if (expanded is null || expanded.Count == 0) return Array.Empty<string>();
        var key = new string[expanded.Count];
        for (int i = 0; i < expanded.Count; i++)
            key[i] = AwaDock.Core.WorkspaceFiles.ToDisplayPath(expanded[i]);
        return key;
    }

    static bool ExpandedKeyEquals(string[]? cached, string[] current)
    {
        if (cached is null || cached.Length != current.Length) return false;
        for (int i = 0; i < cached.Length; i++)
        {
            if (!string.Equals(cached[i], current[i], StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }
}
