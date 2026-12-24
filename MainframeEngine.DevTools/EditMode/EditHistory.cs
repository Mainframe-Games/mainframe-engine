namespace MainframeEngine.DevTools;

/// <summary>A change that can be taken back.</summary>
/// <param name="Slot">Where.</param>
/// <param name="Before">What was there. For <see cref="AddsOrRemoves"/>: null when there was no component.</param>
/// <param name="After">What is there now, likewise.</param>
/// <param name="AddsOrRemoves">Set for a whole component that came or went.</param>
internal sealed record Edit(Slot Slot, object? Before, object? After, ComponentSwitch? AddsOrRemoves = null);

/// <summary>What was changed in edit mode, for undo and redo.</summary>
internal sealed class EditHistory
{
    private const int Most = 1000;

    private readonly List<Edit> _edits = [];
    private int _done; // those from here on were undone

    public bool CanUndo => _done > 0;

    public bool CanRedo => _done < _edits.Count;

    public void Add(Edit edit)
    {
        _edits.RemoveRange(_done, _edits.Count - _done);
        if (_edits.Count == Most)
            _edits.RemoveAt(0);
        _edits.Add(edit);
        _done = _edits.Count;
    }

    /// <summary>Takes back the last change whose entity is still there; false when there is none.</summary>
    public bool Undo()
    {
        while (_done > 0)
        {
            var edit = _edits[--_done];
            if (Apply(edit, edit.Before))
                return true;
        }

        return false;
    }

    public bool Redo()
    {
        while (_done < _edits.Count)
        {
            var edit = _edits[_done++];
            if (Apply(edit, edit.After))
                return true;
        }

        return false;
    }

    private static bool Apply(Edit edit, object? value)
    {
        if (edit.AddsOrRemoves is { } component)
            return component.Apply(value);
        if (!edit.Slot.Exists)
            return false;
        edit.Slot.Set(value);
        return true;
    }
}
