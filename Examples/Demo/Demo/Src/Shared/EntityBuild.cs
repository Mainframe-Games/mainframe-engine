using System.Numerics;
using Color = System.Drawing.Color;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>Helpers for building scenes of entities.</summary>
public static class EntityBuild
{
    /// <summary>A rotation from degrees around X, Y and Z, in the order of a node's <c>RotationDegrees</c>. Rounded, so that every processor writes the same scene file.</summary>
    public static Quaternion Turn(float x, float y, float z = 0)
    {
        var turn = Quaternion.CreateFromYawPitchRoll(float.DegreesToRadians(y), float.DegreesToRadians(x), float.DegreesToRadians(z));
        return new Quaternion(MathF.Round(turn.X, 6), MathF.Round(turn.Y, 6), MathF.Round(turn.Z, 6), MathF.Round(turn.W, 6));
    }

    /// <summary>The rotation of something at <paramref name="from"/> that looks at <paramref name="to"/>.</summary>
    public static Quaternion Facing(Vector3 from, Vector3 to)
    {
        var way = Vector3.Normalize(to - from);
        return Quaternion.CreateFromYawPitchRoll(MathF.Atan2(-way.X, -way.Z), MathF.Asin(way.Y), 0);
    }

    /// <summary>A mesh in one plain colour.</summary>
    public static MeshInstance Plain(Mesh mesh, Color color) =>
        new(ResourceHandle.Of(mesh), ResourceHandle.Of<Material>(new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = color }));

    /// <summary>The sky and the light of the plain 3D scenes.</summary>
    public static SceneEnvironment PlainSky() => new() { Sky = new Sky { Mode = SkyEnvironmentType.Procedural } };
}
