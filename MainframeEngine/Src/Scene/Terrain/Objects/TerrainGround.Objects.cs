using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine;

/// <content>Where scattered objects stand (docs/worlds/terrain.md#objects).</content>
public sealed partial class TerrainGround
{
    /// <summary>Which of a type's scenes object <paramref name="id"/> shows: <c>VariantHash(id) % Scenes.Length</c>.</summary>
    public static uint VariantHash(int id)
    {
        var x = (uint)id * 0x9E3779B9u;
        x ^= x >> 16;
        x *= 0x85EBCA6Bu;
        return x ^ (x >> 13);
    }

    /// <summary>Changes with the list of types and everything in it.</summary>
    internal int ObjectTypesStamp()
    {
        var hash = new HashCode();
        hash.Add(_data.ObjectTypes);
        foreach (var type in _data.ObjectTypes)
        {
            hash.Add(type);
            hash.Add(type?.Version ?? 0);
        }

        return hash.ToHashCode();
    }

    /// <summary>The type of an object, or null for one that the data has no more.</summary>
    internal ScatterObjectType? TypeOf(in TerrainObject o) => (uint)o.Type < (uint)_data.ObjectTypes.Length ? _data.ObjectTypes[o.Type] : null;

    /// <summary>Where an object stands on the ground, from the map's corner.</summary>
    internal LocalTransform PlaceOf(ScatterObjectType type, in TerrainObject o)
    {
        var height = _data.Grid.HeightAt(_data.BedHeights, o.X, o.Z);
        return new LocalTransform(
            new Vector3(o.X, height - type.SinkMeters * o.Scale, o.Z), Quaternion.CreateFromAxisAngle(Vector3.UnitY, float.DegreesToRadians(o.YawDegrees)), new Vector3(o.Scale));
    }

    /// <summary>Whether an object is over the triangles around <paramref name="vertices"/>.</summary>
    internal bool StandsOn(in TerrainObject o, Rect2I vertices)
    {
        var s = _data.VertexSpacing;
        return o.X >= (vertices.Position.X - 1) * s && o.X <= vertices.End.X * s && o.Z >= (vertices.Position.Y - 1) * s && o.Z <= vertices.End.Y * s;
    }
}
