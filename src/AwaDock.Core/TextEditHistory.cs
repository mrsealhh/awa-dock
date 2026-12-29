using System;
using System.Collections.Generic;

namespace AwaDock.Core;

/// <summary>
/// 有界文本撤销 / 重做历史：快照式、确定性、无 UI 依赖。
/// 同时限制步数与总字符预算；超过预算时从最旧快照开始淘汰，但至少保留最近一步。
/// </summary>
public sealed class TextEditHistory
{
    public const int DefaultMaxSteps = 100;
    public const int DefaultMaxTotalChars = 8 * 1024 * 1024;

    readonly int _maxSteps;
    readonly int _maxTotalChars;
    readonly List<string> _undo = new();
    readonly List<string> _redo = new();
    int _undoChars;
    int _redoChars;
    string _current = string.Empty;

    public TextEditHistory(int maxSteps = DefaultMaxSteps, int maxTotalChars = DefaultMaxTotalChars)
    {
        _maxSteps = Math.Max(1, maxSteps);
        _maxTotalChars = Math.Max(1, maxTotalChars);
    }

    public TextEditHistory(string? initialText, int maxSteps = DefaultMaxSteps, int maxTotalChars = DefaultMaxTotalChars)
        : this(maxSteps, maxTotalChars)
    {
        _current = initialText ?? string.Empty;
    }

    public string Current => _current;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;
    public int TotalChars => _undoChars + _redoChars;
    public int MaxSteps => _maxSteps;
    public int MaxTotalChars => _maxTotalChars;

    /// <summary>重置历史并把当前文本设为 <paramref name="text"/>，撤销 / 重做栈清空。</summary>
    public void Reset(string? text)
    {
        _current = text ?? string.Empty;
        _undo.Clear();
        _redo.Clear();
        _undoChars = 0;
        _redoChars = 0;
    }

    /// <summary>
    /// 记录一次新文本。与当前文本相同则去重返回 false；新编辑会清除重做分支。
    /// </summary>
    public bool Push(string? text)
    {
        string next = text ?? string.Empty;
        if (string.Equals(next, _current, StringComparison.Ordinal)) return false;
        _undo.Add(_current);
        _undoChars += _current.Length;
        _redo.Clear();
        _redoChars = 0;
        _current = next;
        TrimOldest();
        return true;
    }

    /// <summary>撤销一步；没有可撤销历史时返回 false 并将 <paramref name="text"/> 设为当前文本。</summary>
    public bool Undo(out string text)
    {
        if (_undo.Count == 0)
        {
            text = _current;
            return false;
        }
        int last = _undo.Count - 1;
        string previous = _undo[last];
        _undo.RemoveAt(last);
        _undoChars -= previous.Length;
        _redo.Add(_current);
        _redoChars += _current.Length;
        _current = previous;
        TrimOldest();
        text = previous;
        return true;
    }

    /// <summary>重做一步；没有可重做历史时返回 false 并将 <paramref name="text"/> 设为当前文本。</summary>
    public bool Redo(out string text)
    {
        if (_redo.Count == 0)
        {
            text = _current;
            return false;
        }
        int last = _redo.Count - 1;
        string next = _redo[last];
        _redo.RemoveAt(last);
        _redoChars -= next.Length;
        _undo.Add(_current);
        _undoChars += _current.Length;
        _current = next;
        TrimOldest();
        text = next;
        return true;
    }

    void TrimOldest()
    {
        // 步数上限：undo 栈从最旧开始淘汰；redo 栈同理（保留最近可重做项）。
        while (_undo.Count > _maxSteps) RemoveUndoAt(0);
        while (_redo.Count > _maxSteps) RemoveRedoAt(0);

        // 字符预算：优先淘汰最旧 undo 快照，至少保留最近一步 undo。
        while (_undoChars + _redoChars > _maxTotalChars && _undo.Count > 1)
            RemoveUndoAt(0);
        // 若要保留最近一步 undo 后仍超预算，再淘汰最远的重做分支（保留最近可重做项）。
        while (_undoChars + _redoChars > _maxTotalChars && _redo.Count > 1)
            RemoveRedoAt(0);
    }

    void RemoveUndoAt(int index)
    {
        string value = _undo[index];
        _undo.RemoveAt(index);
        _undoChars -= value.Length;
    }

    void RemoveRedoAt(int index)
    {
        string value = _redo[index];
        _redo.RemoveAt(index);
        _redoChars -= value.Length;
    }
}
