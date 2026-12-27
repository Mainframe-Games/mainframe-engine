using System.Numerics;

namespace MainframeEngine;

/// <summary>How a <see cref="Ecs.Forest"/> chooses its trees' levels of detail (ADR 0172).</summary>
public enum TreeLodSelection : byte
{
    /// <summary>A chunk draws one level, chosen by its bounds centre's distance.</summary>
    PerChunk,

    /// <summary>Each tree chooses its level by its own distance (in the vertex shader), cross-fading between levels.</summary>
    PerInstance,
}

/// <summary>Where one tree of a <see cref="TreePlacements"/> stands, on the entity of its <see cref="Ecs.Forest"/>.</summary>
/// <param name="Position">The trunk base.</param>
/// <param name="Yaw">Rotation about +Y, radians.</param>
/// <param name="Scale">Uniform scale (1 = the generated size).</param>
/// <param name="Species">Index into <see cref="TreePlacements.Species"/>.</param>
public readonly record struct TreePlacement(Vector3 Position, float Yaw, float Scale, int Species);

/// <summary>The trees of a <see cref="Ecs.Forest"/>: what kinds there are, and where each one stands. Thousands of them are a resource, not entities.</summary>
[EditorIcon("tree")]
public sealed class TreePlacements : Resource
{
    /// <summary>Numbers per tree in <see cref="Data"/>: x, y, z, yaw, scale, species.</summary>
    internal const int Stride = 6;

    /// <summary>The species of a tree that is not there any more.</summary>
    private const int Taken = -1;

    private readonly List<TreePlacement> _taken = [];
    private int _version;

    /// <summary>No trees yet.</summary>
    public TreePlacements()
    {
    }

    /// <summary>With these trees.</summary>
    /// <param name="species">The kinds.</param>
    /// <param name="trees">Where they stand.</param>
    public TreePlacements(TreeSpecies[] species, ReadOnlySpan<TreePlacement> trees)
    {
        Species = species;
        Set(trees);
    }

    /// <summary>The kinds of trees, which placements name by their index.</summary>
    [Export]
    public TreeSpecies[] Species
    {
        get;
        set
        {
            field = value ?? [];
            NotifyChanged();
        }
    } = [];

    /// <summary><see cref="Stride"/> numbers for each tree.</summary>
    [Export]
    internal float[] Data
    {
        get;
        set
        {
            field = value ?? [];
            _taken.Clear();
            NotifyChanged();
        }
    } = [];

    /// <summary>How many trees there are, those that were <see cref="Take">taken</see> out included.</summary>
    public int Count => Data.Length / Stride;

    /// <summary>One of them.</summary>
    /// <param name="index">Which one, below <see cref="Count"/>.</param>
    public TreePlacement this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            return PlacementAt(Data, index);
        }
    }

    /// <summary>Replaces them all. Forests that have them are built again in the same frame.</summary>
    /// <param name="trees">Where they stand.</param>
    public void Set(ReadOnlySpan<TreePlacement> trees) => Data = Pack(trees);

    /// <summary>
    /// Takes one tree out: to fell it, burn it or carry it away as an entity of its own. The others keep their index and the forests stand as they are: only the batches and
    /// the trunks that it was part of are written again, in the same frame.
    /// </summary>
    /// <param name="index">Which one, below <see cref="Count"/>.</param>
    /// <returns>Where it stood.</returns>
    /// <exception cref="InvalidOperationException">It is not there any more.</exception>
    public TreePlacement Take(int index)
    {
        if (IsTaken(index))
            throw new InvalidOperationException($"Tree {index} was taken out before.");
        var tree = PlacementAt(Data, index);
        Data[index * Stride + Stride - 1] = Taken;
        _taken.Add(tree);
        DropPrepared(); // it has the tree
        EmitChanged();
        return tree;
    }

    /// <summary>Whether a tree was taken out (<see cref="Take"/>). Its <see cref="TreePlacement.Species"/> is −1 then.</summary>
    /// <param name="index">Which one, below <see cref="Count"/>.</param>
    public bool IsTaken(int index) => this[index].Species < 0;

    /// <summary>What was taken out since the trees were set, in that order.</summary>
    internal IReadOnlyList<TreePlacement> TakenOut => _taken;

    /// <summary>The variant that a tree at <paramref name="position"/> is among <paramref name="count"/>: a hash of its X and Z.</summary>
    /// <param name="position">Where it stands.</param>
    /// <param name="count">How many variants its species has.</param>
    public static int VariantOf(Vector3 position, int count)
    {
        if (count <= 1)
            return 0;
        var h = unchecked((uint)BitConverter.SingleToInt32Bits(position.X) * 0x9E3779B1u ^ (uint)BitConverter.SingleToInt32Bits(position.Z) * 0x85EBCA77u);
        h ^= h >> 15;
        h = unchecked(h * 0x2C1B3C6Du);
        h ^= h >> 12;
        return (int)(h % (uint)count);
    }

    /// <summary>The chunk of a position: its X and Z ÷ <paramref name="chunkSize"/>, floored.</summary>
    internal static Vector2I ChunkOf(Vector3 position, float chunkSize) =>
        new((int)MathF.Floor(position.X / chunkSize), (int)MathF.Floor(position.Z / chunkSize));

    internal static TreePlacement PlacementAt(float[] data, int index)
    {
        var p = data.AsSpan(index * Stride, Stride);
        return new TreePlacement(new Vector3(p[0], p[1], p[2]), p[3], p[4], (int)p[5]);
    }

    /// <summary><see cref="Stride"/> numbers for each of <paramref name="placements"/>.</summary>
    internal static float[] Pack(ReadOnlySpan<TreePlacement> placements)
    {
        var data = new float[placements.Length * Stride];
        for (var i = 0; i < placements.Length; i++)
        {
            var p = placements[i];
            ReadOnlySpan<float> row = [p.Position.X, p.Position.Y, p.Position.Z, p.Yaw, p.Scale, p.Species];
            row.CopyTo(data.AsSpan(i * Stride));
        }

        return data;
    }

    /// <summary>Changes with the trees and with a property of their species.</summary>
    internal int Version
    {
        get
        {
            var version = _version;
            foreach (var kind in Species)
                version += kind?.Version ?? 0;
            return version;
        }
    }

    /// <summary>What a loading thread has built, for the first forest that has these settings.</summary>
    internal TreeStand? Prepared { get; private set; }

    /// <summary>Keeps <paramref name="stand"/> as <see cref="Prepared"/>, until a forest takes it or the trees go without one having come.</summary>
    internal void Prepare(TreeStand stand)
    {
        stand.MakeReady();
        Prepared = stand;
        AddHandle(static trees => ((TreePlacements)trees).DropPrepared());
    }

    /// <summary>The prepared stand if it was built with <paramref name="settings"/>; there is none afterwards.</summary>
    internal TreeStand? TakePrepared(in TreeStandSettings settings)
    {
        if (Prepared is { } stand && stand.Settings == settings)
        {
            Prepared = null;
            return stand;
        }

        DropPrepared();
        return null;
    }

    private void DropPrepared()
    {
        Prepared?.Release();
        Prepared = null;
    }

    private void NotifyChanged()
    {
        _version++;
        EmitChanged();
    }
}
