namespace MainframeEngine;

/// <summary>The trees of a <see cref="Ecs.Forest"/>: what kinds there are, and where each one stands. Thousands of them are a resource, not entities.</summary>
[EditorIcon("tree")]
public sealed class TreePlacements : Resource
{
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

    /// <summary><see cref="TreeScatter.PlacementStride"/> numbers for each tree.</summary>
    [Export]
    internal float[] Data
    {
        get;
        set
        {
            field = value ?? [];
            NotifyChanged();
        }
    } = [];

    /// <summary>How many trees there are.</summary>
    public int Count => Data.Length / TreeScatter.PlacementStride;

    /// <summary>One of them.</summary>
    /// <param name="index">Which one, below <see cref="Count"/>.</param>
    public TreePlacement this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfNegative(index);
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, Count);
            return TreeScatter.PlacementAt(Data, index);
        }
    }

    /// <summary>Replaces them all. Forests that have them are built again in the same frame.</summary>
    /// <param name="trees">Where they stand.</param>
    public void Set(ReadOnlySpan<TreePlacement> trees) => Data = TreeScatter.Pack(trees);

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
    internal TreeStand? Prepared { get; set; }

    private void NotifyChanged()
    {
        _version++;
        EmitChanged();
    }
}
