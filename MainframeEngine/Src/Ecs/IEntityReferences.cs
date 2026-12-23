using System.Runtime.CompilerServices;

namespace MainframeEngine.Ecs;

/// <summary>
/// For a component with <see cref="Entity"/> fields: names them, so that copies of a <see cref="Prefab"/> refer to each other and not to
/// the entities the prefab was made from. Without it the handles are copied as they are.
/// </summary>
/// <example><code>
/// struct Turret : IEntityReferences
/// {
///     public Entity Target;
///     public float Angle;
///
///     public void VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Target);
/// }
/// </code></example>
public interface IEntityReferences
{
    /// <summary>
    /// Calls <see cref="EntityVisitor.Visit"/> with every <see cref="Entity"/> field. Called once per type, on a default value, so it
    /// names all of them whatever they hold.
    /// </summary>
    void VisitEntities(EntityVisitor visitor);
}

/// <summary>Takes down where the <see cref="Entity"/> fields of a component are; see <see cref="IEntityReferences"/>.</summary>
public readonly ref struct EntityVisitor
{
    private readonly ref byte _component;
    private readonly int _size;
    private readonly List<int> _offsets;

    private EntityVisitor(ref byte component, int size, List<int> offsets)
    {
        _component = ref component;
        _size = size;
        _offsets = offsets;
    }

    /// <summary>Names one field of the component.</summary>
    public void Visit(scoped ref Entity entity)
    {
        var offset = (long)Unsafe.ByteOffset(ref _component, ref Unsafe.As<Entity, byte>(ref entity));
        if (offset < 0 || offset + Unsafe.SizeOf<Entity>() > _size)
            throw new ArgumentException("VisitEntities must name fields of the component itself, not copies of them.", nameof(entity));
        _offsets.Add((int)offset);
    }

    /// <summary>The offsets of the entity fields of a component type, in bytes.</summary>
    internal static int[] OffsetsIn<T>()
        where T : unmanaged
    {
        if (default(T) is not IEntityReferences)
            return [];
        object boxed = default(T);
        var offsets = new List<int>();
        ((IEntityReferences)boxed).VisitEntities(new EntityVisitor(ref Unsafe.As<T, byte>(ref Unsafe.Unbox<T>(boxed)), Unsafe.SizeOf<T>(), offsets));
        return [.. offsets];
    }
}
