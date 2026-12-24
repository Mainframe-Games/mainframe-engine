using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;

namespace MainframeEngine.Networking;

/// <summary>
/// How the fields of a component that are <see cref="ReplicatedAttribute"/> go over the wire, a bit of a mask for each. The generator writes one for every such
/// component; all of it is static, so that the loops over them are compiled for each.
/// </summary>
/// <typeparam name="T">The component type.</typeparam>
public interface IReplicationCodec<T>
    where T : unmanaged
{
    /// <summary>How many fields; 0 for a tag.</summary>
    static abstract int FieldCount { get; }

    /// <summary>The fields that clients blend between snapshots.</summary>
    static abstract ulong Interpolated { get; }

    /// <summary>A new component.</summary>
    static abstract T Create();

    /// <summary>The fields that differ.</summary>
    static abstract ulong Differences(in T a, in T b);

    /// <summary>Writes the fields in <paramref name="mask"/>.</summary>
    static abstract void Write(NetBufferWriter writer, in T value, ulong mask);

    /// <summary>Reads the fields in <paramref name="mask"/>.</summary>
    static abstract void Read(NetBufferReader reader, ref T value, ulong mask);

    /// <summary>Copies the fields in <paramref name="mask"/>.</summary>
    static abstract void Copy(in T source, ref T target, ulong mask);

    /// <summary>Sets the <see cref="Interpolated"/> fields to those between two values; <paramref name="t"/> above 1 goes on past the second.</summary>
    static abstract void Blend(in T first, in T second, float t, ref T target);
}

/// <summary>A component type with <see cref="ReplicatedAttribute"/> fields. Generated code registers them with <see cref="ReplicationRegistry"/>.</summary>
public abstract class ReplicatedComponent
{
    private protected ReplicatedComponent(string name, uint schemaHash, Type type)
    {
        Name = name;
        SchemaHash = schemaHash;
        Type = type;
    }

    /// <summary>The full name of the type, which orders them on the wire.</summary>
    public string Name { get; }

    /// <summary>A hash of its replicated fields: peers whose hashes differ cannot talk to each other.</summary>
    public uint SchemaHash { get; }

    /// <summary>The component type.</summary>
    public Type Type { get; }

    internal abstract ComponentReplicator CreateReplicator(EntityReplication owner, int index);
}

/// <inheritdoc cref="ReplicatedComponent"/>
/// <typeparam name="T">The component type.</typeparam>
/// <typeparam name="TCodec">Its fields on the wire.</typeparam>
/// <param name="name">The full name of the type.</param>
/// <param name="schemaHash">A hash of its replicated fields.</param>
public sealed class ReplicatedComponent<T, TCodec>(string name, uint schemaHash) : ReplicatedComponent(name, schemaHash, typeof(T))
    where T : unmanaged
    where TCodec : IReplicationCodec<T>
{
    internal override ComponentReplicator CreateReplicator(EntityReplication owner, int index) => new ComponentReplicator<T, TCodec>(owner, index);
}

/// <summary>What the engine replicates without being asked, but for <see cref="Networked.Transform"/>.</summary>
internal static class EngineReplication
{
    public static ReplicatedComponent[] Components { get; } =
    [
        new ReplicatedComponent<LocalTransform, TransformCodec>("MainframeEngine.Ecs.LocalTransform", 1),
        new ReplicatedComponent<LocalTransform2D, Transform2DCodec>("MainframeEngine.Ecs.LocalTransform2D", 1),
        new ReplicatedComponent<Networked, NetworkedCodec>("MainframeEngine.Ecs.Networked", 1),
        new ReplicatedComponent<WorldCell, WorldCellCodec>("MainframeEngine.Ecs.WorldCell", 1),
    ];

    internal readonly struct TransformCodec : IReplicationCodec<LocalTransform>
    {
        public static int FieldCount => 3;

        public static ulong Interpolated => 0b111;

        public static LocalTransform Create() => LocalTransform.Identity;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Differences(in LocalTransform a, in LocalTransform b) =>
            (a.Translation.Equals(b.Translation) ? 0UL : 1) | (a.Rotation.Equals(b.Rotation) ? 0UL : 2) | (a.Scale.Equals(b.Scale) ? 0UL : 4);

        public static void Write(NetBufferWriter writer, in LocalTransform value, ulong mask)
        {
            if ((mask & 1) != 0)
                writer.Write(in value.Translation);
            if ((mask & 2) != 0)
                writer.Write(in value.Rotation);
            if ((mask & 4) != 0)
                writer.Write(in value.Scale);
        }

        public static void Read(NetBufferReader reader, ref LocalTransform value, ulong mask)
        {
            if ((mask & 1) != 0)
                NetCodec.Read(reader, out value.Translation);
            if ((mask & 2) != 0)
                NetCodec.Read(reader, out value.Rotation);
            if ((mask & 4) != 0)
                NetCodec.Read(reader, out value.Scale);
        }

        public static void Copy(in LocalTransform source, ref LocalTransform target, ulong mask)
        {
            if ((mask & 1) != 0)
                target.Translation = source.Translation;
            if ((mask & 2) != 0)
                target.Rotation = source.Rotation;
            if ((mask & 4) != 0)
                target.Scale = source.Scale;
        }

        public static void Blend(in LocalTransform first, in LocalTransform second, float t, ref LocalTransform target)
        {
            target.Translation = NetLerp.Lerp(first.Translation, second.Translation, t);
            target.Rotation = NetLerp.Lerp(first.Rotation, second.Rotation, t);
            target.Scale = NetLerp.Lerp(first.Scale, second.Scale, t);
        }
    }

    internal readonly struct Transform2DCodec : IReplicationCodec<LocalTransform2D>
    {
        public static int FieldCount => 4;

        public static ulong Interpolated => 0b1111;

        public static LocalTransform2D Create() => LocalTransform2D.Identity;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ulong Differences(in LocalTransform2D a, in LocalTransform2D b) =>
            (a.Translation.Equals(b.Translation) ? 0UL : 1) | (a.Rotation.Equals(b.Rotation) ? 0UL : 2) | (a.Scale.Equals(b.Scale) ? 0UL : 4) | (a.Skew.Equals(b.Skew) ? 0UL : 8);

        public static void Write(NetBufferWriter writer, in LocalTransform2D value, ulong mask)
        {
            if ((mask & 1) != 0)
                writer.Write(in value.Translation);
            if ((mask & 2) != 0)
                writer.Write(value.Rotation);
            if ((mask & 4) != 0)
                writer.Write(in value.Scale);
            if ((mask & 8) != 0)
                writer.Write(value.Skew);
        }

        public static void Read(NetBufferReader reader, ref LocalTransform2D value, ulong mask)
        {
            if ((mask & 1) != 0)
                NetCodec.Read(reader, out value.Translation);
            if ((mask & 2) != 0)
                NetCodec.Read(reader, out value.Rotation);
            if ((mask & 4) != 0)
                NetCodec.Read(reader, out value.Scale);
            if ((mask & 8) != 0)
                NetCodec.Read(reader, out value.Skew);
        }

        public static void Copy(in LocalTransform2D source, ref LocalTransform2D target, ulong mask)
        {
            if ((mask & 1) != 0)
                target.Translation = source.Translation;
            if ((mask & 2) != 0)
                target.Rotation = source.Rotation;
            if ((mask & 4) != 0)
                target.Scale = source.Scale;
            if ((mask & 8) != 0)
                target.Skew = source.Skew;
        }

        public static void Blend(in LocalTransform2D first, in LocalTransform2D second, float t, ref LocalTransform2D target)
        {
            target.Translation = NetLerp.Lerp(first.Translation, second.Translation, t);
            // The short way round: a body's angle jumps from pi to -pi.
            target.Rotation = first.Rotation + (MathF.IEEERemainder(second.Rotation - first.Rotation, MathF.Tau) * t);
            target.Scale = NetLerp.Lerp(first.Scale, second.Scale, t);
            target.Skew = NetLerp.Lerp(first.Skew, second.Skew, t);
        }
    }

    internal readonly struct NetworkedCodec : IReplicationCodec<Networked>
    {
        public static int FieldCount => 1;

        public static ulong Interpolated => 0;

        public static Networked Create() => new();

        public static ulong Differences(in Networked a, in Networked b) => a.Authority == b.Authority ? 0UL : 1;

        public static void Write(NetBufferWriter writer, in Networked value, ulong mask) => writer.WriteVarUInt64(value.Authority);

        public static void Read(NetBufferReader reader, ref Networked value, ulong mask) => value.Authority = reader.ReadVarUInt64();

        public static void Copy(in Networked source, ref Networked target, ulong mask)
        {
            if (mask != 0)
                target.Authority = source.Authority;
        }

        public static void Blend(in Networked first, in Networked second, float t, ref Networked target)
        {
        }
    }

    internal readonly struct WorldCellCodec : IReplicationCodec<WorldCell>
    {
        public static int FieldCount => 1;

        public static ulong Interpolated => 0;

        public static WorldCell Create() => default;

        public static ulong Differences(in WorldCell a, in WorldCell b) => a == b ? 0UL : 1;

        public static void Write(NetBufferWriter writer, in WorldCell value, ulong mask)
        {
            writer.Write(value.X);
            writer.Write(value.Y);
            writer.Write(value.Z);
        }

        public static void Read(NetBufferReader reader, ref WorldCell value, ulong mask) =>
            value = new WorldCell(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());

        public static void Copy(in WorldCell source, ref WorldCell target, ulong mask)
        {
            if (mask != 0)
                target = source;
        }

        public static void Blend(in WorldCell first, in WorldCell second, float t, ref WorldCell target)
        {
        }
    }
}
