using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>Something a developer did, which can be taken back.</summary>
internal abstract class EditChange
{
    /// <summary>Puts back how it was, or for true how it was made. False when what it was done to is gone.</summary>
    public abstract bool Apply(bool made);

    /// <summary>It is no longer in the history: nobody asks for it again.</summary>
    public virtual void Forget()
    {
    }
}

/// <summary>A value was changed.</summary>
/// <param name="slot">A <see cref="Slot.Whole"/> one.</param>
/// <param name="before">What it was.</param>
/// <param name="after">What it is now.</param>
/// <param name="place">Where files have the entity; null for a resource.</param>
internal sealed class ValueChange(Slot slot, object? before, object? after, FilePlace? place) : EditChange
{
    public FilePlace? Place => place;

    /// <summary>The entity on which it was changed, for a resource: many of those have no name of their own.</summary>
    public string? SeenOn { get; init; }

    public Slot Slot => slot;

    public object? Before => before;

    public object? After => after;

    public override bool Apply(bool made)
    {
        if (!slot.Exists)
            return false;
        slot.Set(made ? after : before);
        return true;
    }
}

/// <summary>An entity got a component, or lost one.</summary>
/// <param name="component">Which.</param>
/// <param name="before">Its value then; null for none.</param>
/// <param name="after">Its value now, likewise.</param>
/// <param name="place">Where files have the entity.</param>
internal sealed class ComponentChange(ComponentSwitch component, object? before, object? after, FilePlace place) : EditChange
{
    public FilePlace Place => place;

    public ComponentSwitch Component => component;

    public object? Before => before;

    public object? After => after;

    public override bool Apply(bool made) => component.Apply(made ? after : before);
}

/// <summary>An entity was pasted or deleted, with what is attached to it.</summary>
/// <param name="entity">Which.</param>
/// <param name="pasted">What was pasted; null for a deletion.</param>
/// <param name="origins">Where files have what each pasted entity was copied from.</param>
internal sealed class EntityChange(EntitySwitch entity, EntityCopy? pasted = null, IReadOnlyDictionary<Entity, FilePlace>? origins = null) : EditChange
{
    public EntityCopy? Pasted => pasted;

    /// <summary>The scene file that it was pasted into; null while there was none.</summary>
    public string? Level { get; init; }

    public IReadOnlyDictionary<Entity, FilePlace> Origins => origins ?? new Dictionary<Entity, FilePlace>();

    public EntitySwitch Entity => entity;

    public bool IsPasted => pasted is not null;

    public override bool Apply(bool made) => made == IsPasted ? entity.Show() : entity.Hide();

    public override void Forget() => entity.Despawn(); // if it is out of the game
}

/// <summary>What was changed in edit mode, for undo and redo.</summary>
internal sealed class EditHistory
{
    private readonly List<EditChange> _changes = [];
    private int _done; // those from here on were undone

    /// <summary>Goes up whenever something is done, undone or forgotten.</summary>
    public int Version { get; private set; }

    public bool CanUndo => _done > 0;

    public bool CanRedo => _done < _changes.Count;

    /// <summary>What was done and not undone, from the first.</summary>
    public IEnumerable<EditChange> Done => _changes.Take(_done);

    public void Add(EditChange change)
    {
        for (var i = _done; i < _changes.Count; i++)
            _changes[i].Forget();
        _changes.RemoveRange(_done, _changes.Count - _done);
        _changes.Add(change);
        _done = _changes.Count;
        Version++;
    }

    /// <summary>Takes back the last change whose entity is still there; false when there is none.</summary>
    public bool Undo()
    {
        Version++;
        while (_done > 0)
        {
            if (_changes[--_done].Apply(made: false))
                return true;
        }

        return false;
    }

    public bool Redo()
    {
        Version++;
        while (_done < _changes.Count)
        {
            if (_changes[_done++].Apply(made: true))
                return true;
        }

        return false;
    }

    /// <summary>Forgets everything, and leaves the game as it is.</summary>
    public void Clear()
    {
        foreach (var change in _changes)
            change.Forget();
        _changes.Clear();
        _done = 0;
        Version++;
    }
}
