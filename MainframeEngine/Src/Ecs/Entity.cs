namespace MainframeEngine.Ecs;

/// <summary>
/// A handle to an entity of a <see cref="World"/> (docs/engine/ecs.md): a 32-bit index and a 32-bit generation in 64
/// bits. Despawning an entity raises its index's generation, so a handle kept after that fails
/// <see cref="World.IsAlive"/> instead of naming whichever entity reuses the index. <c>default</c> is
/// <see cref="Null"/> and is never alive.
/// </summary>
public readonly struct Entity : IEquatable<Entity>
{
    /// <summary>The handle of no entity.</summary>
    public static readonly Entity Null;

    /// <summary>The entity's slot in its world's entity table. Slots are reused after a despawn.</summary>
    public readonly int Index;

    /// <summary>How many times the slot had been reused when this handle was made, counted from 1; 0 only in <see cref="Null"/>.</summary>
    public readonly uint Generation;

    internal Entity(int index, uint generation)
    {
        Index = index;
        Generation = generation;
    }

    /// <summary>True for <see cref="Null"/>.</summary>
    public bool IsNull => Generation == 0;

    /// <summary>The handle as one 64-bit value (generation in the high half), for files and network messages.</summary>
    public ulong Bits => ((ulong)Generation << 32) | (uint)Index;

    /// <summary>The handle <see cref="Bits"/> came from.</summary>
    public static Entity FromBits(ulong bits) => new((int)(uint)bits, (uint)(bits >> 32));

    /// <inheritdoc/>
    public bool Equals(Entity other) => Index == other.Index && Generation == other.Generation;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Entity other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Index, Generation);

    /// <summary>Same index and generation.</summary>
    public static bool operator ==(Entity left, Entity right) => left.Equals(right);

    /// <summary>A different index or generation.</summary>
    public static bool operator !=(Entity left, Entity right) => !left.Equals(right);

    /// <summary><c>12v3</c>: index 12, generation 3; <c>null</c> for <see cref="Null"/>.</summary>
    public override string ToString() => IsNull ? "null" : $"{Index}v{Generation}";
}
