using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Which boxes can throw a shadow on something that a camera sees in one: those on the way from a light with a shadow map to the ground its map covers. It is generous, but it
/// leaves out nearly all of a large world.
/// </summary>
internal sealed class ShadowReach
{
    private readonly List<(Vector3 Direction, float Radius)> _suns = [];
    private readonly List<(Vector3 Position, float Range)> _lamps = [];
    private Vector3 _camera;

    /// <summary>Reads the lights of a world.</summary>
    public void Read(LightEnvironment lights, Vector3 camera)
    {
        _suns.Clear();
        _lamps.Clear();
        _camera = camera;
        foreach (var sun in lights.DirectionalLights)
        {
            if (sun.CastsShadows)
                _suns.Add((Vector3.Normalize(sun.Direction), RadiusOf(sun)));
        }

        foreach (var lamp in lights.PointLights)
        {
            if (lamp.CastsShadows)
                _lamps.Add((lamp.Position, lamp.Range));
        }

        foreach (var lamp in lights.SpotLights)
        {
            if (lamp.CastsShadows)
                _lamps.Add((lamp.Position, lamp.Range));
        }
    }

    /// <summary>Whether something in <paramref name="box"/> may throw a shadow into a map.</summary>
    public bool Holds(in Aabb box)
    {
        var (middle, size) = (box.Center - _camera, box.Extents.Length());
        foreach (var (direction, radius) in _suns)
        {
            var reach = radius + size;
            var along = Vector3.Dot(middle, direction); // negative: on the side of the sun
            if (along <= reach && middle.LengthSquared() - along * along <= reach * reach)
                return true;
        }

        foreach (var (position, range) in _lamps)
        {
            if (MeshRenderer.SphereIntersects(box, position, range))
                return true;
        }

        return false;
    }

    // Around the camera: the far corners of the last cascade and what a cascade is grown by to be used again, or the corners of the box of the far shadow, which follows
    // in steps of a quarter of its size.
    private static float RadiusOf(DirectionalLight sun)
    {
        var cascades = sun.MaxShadowDistance * 2f;
        if (!sun.FarShadowEnabled)
            return cascades;
        return sun.FarShadowDistance > 0f ? MathF.Max(cascades, sun.FarShadowDistance * 1.95f) : float.PositiveInfinity;
    }
}
