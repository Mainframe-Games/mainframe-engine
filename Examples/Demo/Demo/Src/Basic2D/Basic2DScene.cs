using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>A dusk of drawn shapes: a sky with a gradient, rolling hills, a sun with rays (<see cref="SunRays"/>), moons around a logo. <see cref="Basic2D"/> has what moves and the controls.</summary>
public static class Basic2DScene
{
    // The world is much larger than the 1280x720 base canvas so zooming out to 0.5 (or a big window) never shows the clear colour.
    public static readonly Vector2 SkySize = new(4000, 2400);
    public const float HillHalfWidth = 2000f;
    public const float HillBottom = 1200f;

    public static EntityScene Build()
    {
        using var world = new World();
        // The sky is a flat zenith-coloured backdrop covering the whole world; the dusk gradient is a band across the
        // original 1280x720 canvas height and a flat horizon-coloured haze continues below it. (One gradient over the
        // whole backdrop would stretch the ramp and wash out the default view.)
        var zenith = new Vector4(0.09f, 0.15f, 0.36f, 1);
        var horizon = new Vector4(0.98f, 0.55f, 0.36f, 1);
        var sun = new Vector2(260, -120);
        var haze = SkySize.Y / 2 - 450;
        var middle = new Vector2(-150, -20);
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform2D(), new CameraView2D(), new Zoomed()),
            ["sky"] = world.Spawn(new LocalTransform2D(), Drawn(new DemoShape { Size = SkySize, Color = zenith }), new DrawOrder(0)),
            ["gradient"] = world.Spawn(new LocalTransform2D(), Drawn(new DemoShape { Size = new Vector2(SkySize.X, 900), Color = zenith, ColorBottom = horizon }), new DrawOrder(1)),
            ["haze"] = world.Spawn(new LocalTransform2D(new(0, 450 + haze / 2)), Drawn(new DemoShape { Size = new Vector2(SkySize.X, haze), Color = horizon }), new DrawOrder(1)),
            ["rays"] = world.Spawn(new LocalTransform2D(sun), Drawn(new SunRays()), new DrawOrder(2), new Animated2D()),
            ["disc"] = world.Spawn(new LocalTransform2D(sun), Drawn(new DemoShape { Kind = DemoShapeKind.Circle, Radius = 80f, Color = new Vector4(1f, 0.86f, 0.45f, 1) }), new DrawOrder(3)),
            ["farHills"] = Hill(4, 120f, 70f, 0.002f, new Vector4(0.36f, 0.24f, 0.5f, 1)),
            ["midHills"] = Hill(5, 200f, 60f, 0.004f, new Vector4(0.22f, 0.16f, 0.38f, 1)),
            ["nearHills"] = Hill(6, 290f, 40f, 0.007f, new Vector4(0.1f, 0.08f, 0.2f, 1)),
            ["orbit"] = world.Spawn(new LocalTransform2D(middle), new Animated2D()),
            ["logo"] = world.Spawn(new LocalTransform2D(middle, 0f, new Vector2(0.35f)), new Sprite(ResourceHandle.Of(ResourceLoader.Load<Texture2D>("Assets/Basic2D/logo.png"))), new DrawOrder(8)),
            ["panel"] = world.Spawn(Panel("Assets/Basic2D/panel.rml")),
        };
        for (var i = 0; i < 6; i++)
        {
            var angle = i * MathF.Tau / 6;
            var moon = new DemoShape
            {
                Kind = DemoShapeKind.Circle,
                Radius = 14f + i * 3,
                Color = new Vector4(0.6f + i * 0.06f, 0.75f, 1f, 0.95f),
                Outline = new Vector4(1, 1, 1, 0.5f),
                OutlineWidth = 2f,
            };
            ids[$"moon{i}"] = world.Spawn(new LocalTransform2D(Rounded(new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * 110f)), new Parent(ids["orbit"]), Drawn(moon), new DrawOrder(7) { Order = i });
        }

        return EntityScene.FromWorld(world, ids);

        Entity Hill(int z, float baseY, float amplitude, float frequency, Vector4 color) => world.Spawn(
            new LocalTransform2D(), Drawn(new DemoShape { Kind = DemoShapeKind.Polygon, Points = Silhouette(baseY, amplitude, frequency), Color = color }), new DrawOrder(z));
    }

    // Rolling hills from x=-2000..2000 down to y=1200, well below the screen even when zoomed out.
    private static Vector2[] Silhouette(float baseY, float amplitude, float frequency)
    {
        const int steps = 120;
        var points = new Vector2[steps + 3];
        for (var i = 0; i <= steps; i++)
        {
            var x = -HillHalfWidth + 2f * HillHalfWidth * i / steps;
            points[i] = Rounded(new Vector2(x, baseY - amplitude * (MathF.Sin(x * frequency) * 0.6f + MathF.Sin(x * frequency * 2.3f + 1.3f) * 0.4f)));
        }

        points[steps + 1] = new Vector2(HillHalfWidth, HillBottom);
        points[steps + 2] = new Vector2(-HillHalfWidth, HillBottom);
        return points;
    }
}
