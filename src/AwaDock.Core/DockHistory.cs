using System;
using System.Collections.Generic;

namespace AwaDock.Core;

/// <summary>
/// 有界停靠布局历史：只保存本次会话内的布局快照（不跨重启持久化）。
/// 撤销栈与重做栈各自最多保留 <see cref="Capacity"/> 步；新操作会清空重做栈。
/// </summary>
public sealed class DockHistory
{
    public const int DefaultCapacity = 20;

    readonly List<DockState> _undo = new();
    readonly List<DockState> _redo = new();

    public DockHistory(int capacity = DefaultCapacity)
    {
        Capacity = Math.Max(1, capacity);
    }

    public int Capacity { get; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    /// <summary>记录一次操作前的布局快照。</summary>
    public void Record(DockState before)
    {
        if (before is null) return;
        _undo.Add(before);
        while (_undo.Count > Capacity) _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// <summary>撤销：把当前布局压入重做栈，并返回上一个布局快照。</summary>
    public bool TryUndo(DockState current, out DockState next)
    {
        if (_undo.Count == 0)
        {
            next = current;
            return false;
        }
        next = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(current);
        while (_redo.Count > Capacity) _redo.RemoveAt(0);
        return true;
    }

    /// <summary>重做：把当前布局压回撤销栈，并返回被撤销过的布局快照。</summary>
    public bool TryRedo(DockState current, out DockState next)
    {
        if (_redo.Count == 0)
        {
            next = current;
            return false;
        }
        next = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(current);
        while (_undo.Count > Capacity) _undo.RemoveAt(0);
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
