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

    /// <summary>A place worked out with sines, the same on every processor.</summary>
    public static Vector3 Rounded(Vector3 place) => new(MathF.Round(place.X, 4), MathF.Round(place.Y, 4), MathF.Round(place.Z, 4));

    /// <inheritdoc cref="Rounded(Vector3)"/>
    public static Vector2 Rounded(Vector2 place) => new(MathF.Round(place.X, 4), MathF.Round(place.Y, 4));

    /// <summary>The page with a scene's controls.</summary>
    public static UiPage Panel(string source) => new(source) { Layer = 10, AutoFocus = false };

    /// <summary>Something drawn on the canvas.</summary>
    public static Drawing Drawn(CanvasDrawing picture) => new(ResourceHandle.Of(picture));

    /// <summary>A mesh with a material.</summary>
    public static MeshInstance Shown(Mesh mesh, Material material) => new(ResourceHandle.Of(mesh), ResourceHandle.Of(material));

    /// <summary>A mesh in one plain colour.</summary>
    public static MeshInstance Plain(Mesh mesh, Color color) =>
        Shown(mesh, new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = color });

    /// <summary>The sky and the light of the plain 3D scenes.</summary>
    public static SceneEnvironment PlainSky() => new() { Sky = new Sky { Mode = SkyEnvironmentType.Procedural } };
}
