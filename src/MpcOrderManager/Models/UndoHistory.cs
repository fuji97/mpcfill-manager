namespace MpcOrderManager.Models;

/// <summary>Undo/redo stacks of immutable states. Undo/Redo take the current state and return the one to restore.</summary>
public sealed class UndoHistory<T>(int capacity) where T : class
{
    private readonly LinkedList<T> _undo = new();
    private readonly Stack<T> _redo = new();

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    public void Record(T previous)
    {
        _undo.AddLast(previous);
        if (_undo.Count > capacity) _undo.RemoveFirst();
        _redo.Clear();
    }

    public T? Undo(T current)
    {
        if (_undo.Last is not { } last) return null;
        _undo.RemoveLast();
        _redo.Push(current);
        return last.Value;
    }

    public T? Redo(T current)
    {
        if (!_redo.TryPop(out var next)) return null;
        _undo.AddLast(current);
        return next;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}
