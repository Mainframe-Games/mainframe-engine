using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>What is different now, however many steps it took: a row of the list to keep or revert.</summary>
/// <param name="owner">What it is about: the name of an entity or a resource.</param>
/// <param name="what">What about that.</param>
/// <param name="values">What it was and is.</param>
internal abstract class PendingChange(string owner, string what, string values)
{
    public string Owner => owner;

    public string What => what;

    /// <summary>"0.5 » 0.9".</summary>
    public string Values => values;

    /// <summary>The game has changed it again since: a revert takes that back too.</summary>
    public virtual bool HasMovedOn => false;

    /// <summary>Chosen to be kept.</summary>
    public bool IsKept { get; set; } = true;

    public abstract void Revert();

    /// <summary>Where files have the entity; null for a resource.</summary>
    public virtual FilePlace? Where => null;

    /// <summary>It is about this entity, or one of its own.</summary>
    protected virtual bool IsOf(Entity entity) => false;

    /// <summary>Everything that was done and not undone, one row for each thing that is different.</summary>
    public static List<PendingChange> Of(EditHistory history)
    {
        var rows = new List<PendingChange>();
        foreach (var change in history.Done)
        {
            switch (change)
            {
                case EntityChange { Pasted: { } copy } it:
                    if (PasteWith(rows, copy.Parent) is { } around)
                        around.Append(copy, it.Origins);
                    else
                        rows.Add(new PendingPaste(it));
                    break;
                case EntityChange { Entity.Taken: { } taken } it:
                    Delete(rows, it, taken);
                    break;
                case ComponentChange it:
                    Fold(rows, it);
                    break;
                case ValueChange { Slot: PropertySlot property } it:
                    var known = rows.OfType<PendingProperty>().FirstOrDefault(row => ReferenceEquals(row.Slot.Resource, property.Resource) && row.Slot.Name == property.Name);
                    rows.Remove(known!);
                    rows.Add(new PendingProperty(property, known is null ? it.Before : known.Before, it.After, it.SeenOn));
                    break;
                case ValueChange { Place: { } place } it when ComponentField.Of(it.Slot) is { } field:
                    Fold(rows, field, it, place);
                    break;
            }
        }

        // What was changed on a resource that is new itself is written with it.
        var made = rows.OfType<PendingValue>().Select(static row => (row.After as IResourceHandle)?.Resource).Where(static it => it is { IsExternal: false }).ToHashSet();
        rows.RemoveAll(row => row is PendingValue value && Equals(value.Before, value.After)
            || row is PendingProperty property && (Equals(property.Before, property.After) || (made.Contains(property.Slot.Resource) && ResourceFiles.Find(property.Slot.Resource) is null)));
        return rows;
    }

    private static PendingPaste? PasteWith(List<PendingChange> rows, Entity entity) => rows.OfType<PendingPaste>().FirstOrDefault(row => row.Copy.Contains(entity));

    private static void Delete(List<PendingChange> rows, EntityChange change, EntityCopy taken)
    {
        var root = change.Entity.Entity;
        if (PasteWith(rows, root) is { } around)
        {
            if (around.Copy.Root == root)
                rows.Remove(around); // as if it had never been
            else
                around.Remove(taken);
            return;
        }

        var before = rows.FindAll(row => taken.Sources.Any(row.IsOf));
        rows.RemoveAll(before.Contains);
        rows.Add(new PendingDeletion(change.Entity, before));
    }

    private static void Fold(List<PendingChange> rows, ComponentField field, ValueChange change, FilePlace place)
    {
        if (PasteWith(rows, field.Entity) is { } paste)
        {
            paste.Set(field, field.InFile(change.After));
            return;
        }

        if (rows.OfType<PendingComponent>().FirstOrDefault(row => row.Entity == field.Entity && row.Schema == field.Schema && row.After is not null) is { } added)
        {
            field.Info.SetValue(added.After, field.InFile(change.After));
            return;
        }

        var known = rows.OfType<PendingValue>().FirstOrDefault(row => row.Field.Entity == field.Entity && row.Field.Schema == field.Schema && row.Field.Info == field.Info);
        rows.Remove(known!);
        rows.Add(new PendingValue(field, change.Slot, known is null ? change.Before : known.Before, change.After, place));
    }

    private static void Fold(List<PendingChange> rows, ComponentChange change)
    {
        var (entity, schema) = (change.Component.Entity, change.Component.Schema);
        if (PasteWith(rows, entity) is { } paste)
        {
            paste.Set(entity, schema, change.After);
            return;
        }

        var before = RuntimeHelpers.GetObjectValue(change.Before); // a copy of the struct in the box
        foreach (var value in rows.OfType<PendingValue>().Where(row => row.Field.Entity == entity && row.Field.Schema == schema).ToArray())
        {
            value.Field.Info.SetValue(before, value.Field.InFile(value.Before));
            rows.Remove(value);
        }

        if (rows.OfType<PendingComponent>().FirstOrDefault(row => row.Entity == entity && row.Schema == schema) is { } known)
        {
            before = known.Before;
            rows.Remove(known);
        }

        if (before is not null || change.After is not null)
            rows.Add(new PendingComponent(change.Component, before, RuntimeHelpers.GetObjectValue(change.After), change.Place));
    }

    protected static string Show(World? world, object? value) => value switch
    {
        null => "none",
        bool on => on ? "on" : "off",
        Entity entity => entity.IsNull ? "none" : world is null ? entity.ToString() : EntityList.NameOf(world, entity),
        Resource { ResourcePath: { Length: > 0 } path } => Path.GetFileName(path),
        Resource resource => resource.GetType().Name,
        IResourceHandle handle => Show(world, handle.Resource),
        string text => text.Length == 0 ? "\"\"" : text,
        ICollection many => $"{many.Count} items",
        _ when Numbers.CountIn(value.GetType()) is > 0 and var count => string.Join(", ", Enumerable.Range(0, count).Select(i => Numbers.Format(Numbers.Get(value, i)))),
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };

    // A struct within says only which it is; its fields are too many for a row.
    protected static string Compare(World? world, Slot slot, object? before, object? after)
    {
        var (from, to) = Colors.Is(slot) && before is not null && after is not null ? (Colors.Show(before), Colors.Show(after)) : (Show(world, before), Show(world, after));
        return from == to ? "changed" : $"{from} \u00bb {to}"; // the fonts of the engine have no arrow
    }
}

/// <summary>A field of a component, as files have it.</summary>
internal sealed record ComponentField(World World, Entity Entity, ComponentSchema Schema, FieldInfo Info, MaterialSlot? Material)
{
    public static ComponentField? Of(Slot slot) => slot switch
    {
        FieldSlot { Parent: ComponentSlot component } field => new ComponentField(component.World, component.Entity, component.Schema, component.Type.GetField(field.Name)!, null),
        MaterialSlot material when ComponentSchemas.Find(typeof(MeshInstance)) is { } schema =>
            new ComponentField(material.World, material.Entity, schema, typeof(MeshInstance).GetField(nameof(MeshInstance.Material))!, material),
        _ => null,
    };

    /// <summary>What the component has for a value of the slot: no material, where the slot shows that of the mesh.</summary>
    public object? InFile(object? value) => Material is { } slot && slot.IsOfMesh(value) ? default(ResourceHandle<Material>) : value;
}

/// <summary>A field of a component has another value.</summary>
internal sealed class PendingValue(ComponentField edited, Slot slot, object? before, object? after, FilePlace place)
    : PendingChange(place.Path, $"{edited.Schema.Name}.{edited.Info.Name}", Compare(edited.World, slot, before, after))
{
    public ComponentField Field => edited;

    public object? Before => before;

    public object? After => after;

    public FilePlace Place => place;

    public override FilePlace Where => place;

    protected override bool IsOf(Entity entity) => edited.Entity == entity;

    public override bool HasMovedOn => slot.Exists && !Equals(slot.Get(), after);

    public override void Revert()
    {
        if (slot.Exists)
            slot.Set(before);
    }
}

/// <summary>A property of a resource has another value.</summary>
/// <param name="slot">The property.</param>
/// <param name="before">What it was.</param>
/// <param name="after">What it is.</param>
/// <param name="seenOn">The entity on which it was changed: what a resource without a file of its own is called by.</param>
internal sealed class PendingProperty(PropertySlot slot, object? before, object? after, string? seenOn)
    : PendingChange(
        slot.Resource.ResourcePath is { Length: > 0 } path ? Path.GetFileName(path) : seenOn ?? slot.Resource.GetType().Name,
        slot.Resource.ResourcePath is { Length: > 0 } || seenOn is null ? slot.Name : $"{slot.Resource.GetType().Name}.{slot.Name}",
        Compare(null, slot, before, after))
{
    public PropertySlot Slot => slot;

    public object? Before => before;

    public object? After => after;

    public override bool HasMovedOn => !Equals(slot.Get(), after);

    public override void Revert() => slot.Set(before);
}

/// <summary>An entity has a component more, or one less.</summary>
internal sealed class PendingComponent(ComponentSwitch component, object? before, object? after, FilePlace place)
    : PendingChange(place.Path, component.Schema.Name, before is null ? "added" : after is null ? "removed" : "replaced")
{
    public Entity Entity => component.Entity;

    public ComponentSchema Schema => component.Schema;

    /// <summary>Its value; null for none.</summary>
    public object? Before => before;

    public object? After => after;

    public FilePlace Place => place;

    public override FilePlace Where => place;

    protected override bool IsOf(Entity entity) => component.Entity == entity;

    public override void Revert() => component.Apply(before);
}

/// <summary>An entity was pasted. What was done to it since is part of that.</summary>
internal sealed class PendingPaste(EntityChange change) : PendingChange(change.Pasted!.Places[change.Entity.Entity].Path, "", "pasted")
{
    private readonly Dictionary<Entity, FilePlace> _origins = new(change.Origins);
    private readonly List<(Entity Entity, ComponentSchema Schema, string? Field, object? Value)> _edited = [];

    /// <summary>It as it is to be kept: as it was pasted, and then changed.</summary>
    public EntityCopy Copy { get; } = change.Pasted!.Clone();

    /// <summary>Where files have what its entities were copied from.</summary>
    public IReadOnlyDictionary<Entity, FilePlace> Origins => _origins;

    /// <summary>What was changed after it was pasted; without a field a whole component.</summary>
    public IReadOnlyList<(Entity Entity, ComponentSchema Schema, string? Field, object? Value)> Edited => _edited;

    /// <summary>The scene file that it is to go to.</summary>
    public string? Level => change.Level;

    public override FilePlace Where => Copy.Places[Copy.Root];

    protected override bool IsOf(Entity entity) => Copy.Contains(entity) || Copy.Parent == entity;

    public void Append(EntityCopy copy, IReadOnlyDictionary<Entity, FilePlace> origins)
    {
        Copy.Append(copy);
        foreach (var (entity, origin) in origins)
            _origins[entity] = origin;
    }

    public void Remove(EntityCopy taken)
    {
        Copy.Remove(taken.Sources);
        _edited.RemoveAll(edit => taken.Contains(edit.Entity));
    }

    public void Set(ComponentField field, object? value)
    {
        Copy.Set(field, value);
        _edited.Add((field.Entity, field.Schema, field.Info.Name, value));
    }

    public void Set(Entity entity, ComponentSchema schema, object? value)
    {
        Copy.Set(entity, schema, value);
        _edited.Add((entity, schema, null, value));
    }

    public override void Revert() => change.Entity.Hide();

    /// <summary>Takes it out of the game, because the file has it now.</summary>
    public void Despawn()
    {
        change.Entity.Hide();
        change.Entity.Despawn();
    }
}

/// <summary>An entity was deleted.</summary>
/// <param name="entity">Which.</param>
/// <param name="before">What had been changed on it before.</param>
internal sealed class PendingDeletion(EntitySwitch entity, List<PendingChange> before) : PendingChange(entity.Taken!.Places[entity.Entity].Path, "", "deleted")
{
    public EntityCopy Taken { get; } = entity.Taken!;

    public FilePlace Place => Taken.Places[Taken.Root];

    public override FilePlace Where => Place;

    protected override bool IsOf(Entity other) => Taken.Contains(other);

    public override void Revert()
    {
        entity.Show();
        for (var i = before.Count - 1; i >= 0; i--)
            before[i].Revert();
    }
}
