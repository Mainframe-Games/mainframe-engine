using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Ecs;

/// <summary>Drawings, labels and lights of entities on the 2D canvas, and its look (ADR 0363, docs/2d/sprites-of-entities.md).</summary>
public sealed class CanvasDrawingTests : IDisposable
{
    private static readonly Vector2[] s_house = [new(0, -10), new(10, 0), new(10, 10), new(-10, 10), new(-10, 0)];
    private readonly SceneTree _tree = new(new ServerRegistry());
    private readonly CanvasServer _server;
    private readonly Font _font = Font.FromFile("Assets/UI/fonts/LatoLatin-Regular.ttf");

    public CanvasDrawingTests()
    {
        _server = new CanvasServer(_tree, () => new Vector2(400, 300));
        _tree.Root.SetSize(new Vector2(400, 300));
    }

    public void Dispose()
    {
        _server.Dispose();
        _tree.Shutdown();
    }

    private void Step()
    {
        var time = new GameTime { DeltaTime = 1f / 60f };
        _tree.Tick(time);
        _server.Process(time);
    }

    // A game's own, which a scene can hold.
    public sealed class Bar : CanvasDrawing
    {
        public int Drawn { get; private set; }

        [Export] public float Filled { get; set; }

        protected override void OnDraw()
        {
            Drawn++;
            DrawRect(new Rect2(0, 0, 20f * Filled, 4), Vector4.One);
        }
    }

    [Fact]
    public void ADrawingIsMovedByItsOwnTransformsAndByItsEntity()
    {
        var picture = new CanvasDrawing();
        picture.DrawSetTransform(new Vector2(5, 6), MathF.PI / 2f);
        picture.DrawRect(new Rect2(1, 2, 30, 20), new Vector4(1, 0.5f, 0, 1));
        picture.DrawSetTransform(Vector2.Zero);
        picture.DrawColoredPolygon(s_house, new Vector4(0, 0, 1, 0.5f));
        _tree.World.Spawn(new LocalTransform2D(new Vector2(100, 100), MathF.PI / 2f, Vector2.One), new Drawing(ResourceHandle.Of(picture)) { Color = new Color(1f, 0.5f, 1f, 0.5f) });
        Step();
        var vertices = _server.Frame.Vertices.ToArray();
        Assert.Equal(4 + 5, vertices.Length);
        // The rectangle is turned to (5 - y, 6 + x), and with the entity to (100 - 6 - x, 100 + 5 - y).
        Assert.True(Vector2.Distance(new Vector2(93, 103), vertices[0].Position) < 1e-3f, $"{vertices[0].Position}");
        Assert.True(Vector2.Distance(new Vector2(63, 83), vertices[2].Position) < 1e-3f, $"{vertices[2].Position}");
        Assert.True(Vector2.Distance(new Vector2(110, 100), vertices[4].Position) < 1e-3f, $"{vertices[4].Position}");
        Assert.Equal((new Vector4(1f, 0.25f, 0f, 0.5f), new Vector4(0f, 0f, 1f, 0.25f)), (vertices[0].Color, vertices[4].Color));
    }

    [Fact]
    public void ThePictureOnAPolygonIsMovedTurnedAndScaled()
    {
        _tree.World.Spawn(new LocalTransform2D(new Vector2(50, 50)), new Drawing(ResourceHandle.Of<CanvasDrawing>(new PolygonDrawing
        {
            Polygon = [new(0, 0), new(8, 0), new(0, 8)],
            Texture = Texture2D.FromPixels(4, 4, new byte[64]),
            TextureOffset = new Vector2(1, 2),
            TextureRotation = MathF.PI / 2f,
            TextureScale = new Vector2(2, 3),
        })));
        Step();
        Vector2[] expected = [new(0.5f, 1.5f), new(0.5f, 7.5f), new(-3.5f, 1.5f)];
        for (var i = 0; i < 3; i++)
            Assert.True(Vector2.Distance(expected[i], _server.Frame.Vertices[i].Uv) < 1e-5f, $"{i}: {_server.Frame.Vertices[i].Uv}");
    }

    [Fact]
    public void APolygonHasTheColoursAndTheTextureOfItsPoints()
    {
        _tree.World.Spawn(new LocalTransform2D(new Vector2(100, 50)), new Drawing(ResourceHandle.Of<CanvasDrawing>(new PolygonDrawing
        {
            Polygon = [new(0, 0), new(40, 0), new(40, 20), new(0, 20)],
            UV = [new(0, 0), new(64, 0), new(64, 32), new(0, 32)],
            Texture = Texture2D.FromPixels(64, 32, new byte[64 * 32 * 4]),
            VertexColors = [Colors.Red, Colors.Green, Colors.Blue, Colors.White],
            Offset = new Vector2(5, 5),
        })));
        Step();
        Assert.Equal(6, Assert.Single(_server.Frame.Batches).IndexCount);
        var vertices = _server.Frame.Vertices;
        Assert.Equal((new Vector2(105, 55), new Vector2(145, 75)), (vertices[0].Position, vertices[2].Position));
        Assert.Equal((new Vector2(1, 0), new Vector2(1, 1)), (vertices[1].Uv, vertices[2].Uv));
        Assert.Equal((Vector4)Colors.Blue, vertices[2].Color);
    }

    [Fact]
    public void PointsInsideAPolygonAreForItsPartsOnly()
    {
        var square = new PolygonDrawing { Polygon = [new(0, 0), new(20, 0), new(20, 20), new(0, 20), new(10, 10)], InternalVertexCount = 1 };
        _tree.World.Spawn(new LocalTransform2D(new Vector2(100, 50)), new Drawing(ResourceHandle.Of<CanvasDrawing>(square)));
        Step();
        Assert.Equal(6, Assert.Single(_server.Frame.Batches).IndexCount);
        square.Polygons = [[0, 1, 4], [1, 2, 4], [2, 3, 4], [3, 0, 4]];
        square.QueueRedraw();
        Step();
        Assert.Equal(12, Assert.Single(_server.Frame.Batches).IndexCount);
    }

    [Theory]
    [InlineData(HorizontalAlignment.Left, VerticalAlignment.Top)]
    [InlineData(HorizontalAlignment.Center, VerticalAlignment.Center)]
    [InlineData(HorizontalAlignment.Right, VerticalAlignment.Bottom)]
    public void ALabelIsAlignedOnItsEntity(HorizontalAlignment horizontal, VerticalAlignment vertical)
    {
        var style = new LabelStyle { Font = _font, FontSize = 20, OutlineSize = 0, HorizontalAlignment = horizontal, VerticalAlignment = vertical };
        _tree.World.Spawn(new LocalTransform2D(new Vector2(100, 100)), new TextLabel("One line", ResourceHandle.Of(style)) { Color = Colors.Orange });
        Step();
        var glyphs = _server.Frame.Vertices.ToArray();
        Assert.Equal(7 * 4, glyphs.Length); // the space draws nothing
        Assert.All(glyphs, vertex => Assert.Equal((Vector4)Colors.Orange, vertex.Color));
        var line = new Vector2(_font.GetStringSize("One line", fontSize: 20).X, _font.GetHeight(20));
        var part = new Vector2((int)horizontal, (int)vertical) / 2f;
        var from = new Vector2(100, 100) - line * part;
        Assert.InRange(glyphs.Min(vertex => vertex.Position.X), from.X - 2f, from.X + 4f);
        Assert.InRange(glyphs.Max(vertex => vertex.Position.X), from.X + line.X - 4f, from.X + line.X + 2f);
        Assert.InRange(glyphs.Min(vertex => vertex.Position.Y), from.Y - 1f, from.Y + 10f);
        Assert.InRange(glyphs.Max(vertex => vertex.Position.Y), from.Y + line.Y - 10f, from.Y + line.Y + 1f);
    }

    [Fact]
    public void AShadowIsBehindTheOutlineAndTheOutlineBehindTheText()
    {
        var style = new LabelStyle { Font = _font, FontSize = 20, OutlineSize = 4, OutlineColor = Colors.Red, ShadowColor = Colors.Blue, ShadowOffset = new Vector2(2, 3) };
        _tree.World.Spawn(new LocalTransform2D(new Vector2(100, 100)), new TextLabel("I", ResourceHandle.Of(style)));
        Step();
        var glyphs = _server.Frame.Vertices.ToArray();
        Assert.Equal([(Vector4)Colors.Blue, (Vector4)Colors.Red, Vector4.One], glyphs.Select(vertex => vertex.Color).Distinct());
        Assert.Equal((Vector4)Colors.Blue, glyphs[0].Color);
        Assert.Equal(Vector4.One, glyphs[^1].Color);
    }

    [Fact]
    public void OnDrawRunsWhenItIsFirstShownAndAfterQueueRedraw()
    {
        var bar = new Bar { Filled = 0.5f };
        var handle = ResourceHandle.Of<CanvasDrawing>(bar);
        Step();
        Assert.Equal(0, bar.Drawn);
        for (var i = 0; i < 10; i++)
            _tree.World.Spawn(new LocalTransform2D(new Vector2(10 + i * 30, 10)), new Drawing(handle));
        Step();
        Step();
        Assert.Equal((1, 40), (bar.Drawn, _server.Frame.VertexCount));
        Assert.Single(_server.Frame.Batches);
        Assert.Equal(20f, _server.Frame.Vertices[2].Position.X);
        bar.Filled = 1f;
        Assert.Equal(new Rect2(0, 0, 10, 4), bar.Bounds);
        bar.QueueRedraw();
        Step();
        Assert.Equal((2, 30f), (bar.Drawn, _server.Frame.Vertices[2].Position.X));
    }

    [Fact]
    public void ASpriteADrawingAndALabelOfOneEntityAreInThatOrder()
    {
        var texture = Texture2D.FromPixels(4, 4, new byte[64]);
        var entity = _tree.World.Spawn(new LocalTransform2D(new Vector2(100, 100)), new TextLabel("A", ResourceHandle.Of(new LabelStyle { Font = _font, OutlineSize = 0 })),
            new Drawing(ResourceHandle.Of<CanvasDrawing>(new Bar { Filled = 1f })), new Sprite(ResourceHandle.Of(texture)));
        Step();
        var batches = _server.Frame.Batches;
        Assert.Equal(3, batches.Count);
        Assert.Equal((texture, null), (batches[0].Texture, batches[1].Texture));
        Assert.NotNull(batches[2].Texture);

        _tree.World.Get<TextLabel>(entity).Visible = false;
        _tree.World.Get<Drawing>(entity).Visible = false;
        Step();
        Assert.Single(_server.Frame.Batches);
    }

    [Fact]
    public void TextFromASystemFadingAndMovingAllocateNothingWhileItIsTheSame()
    {
        var style = ResourceHandle.Of(new LabelStyle { Font = _font });
        var world = _tree.World;
        var entities = new Entity[200];
        for (var i = 0; i < entities.Length; i++)
        {
            entities[i] = world.Spawn(new LocalTransform2D(new Vector2(i, i)), new TextLabel(default, style));
            world.Resource<LabelTexts>()[entities[i]] = i.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        Step();
        var before = _server.Frame.VertexCount;
        world.Resource<LabelTexts>()[entities[0]] = "1000";
        Step();
        Assert.Equal(before + 3 * 2 * 4, _server.Frame.VertexCount); // three more characters, with their outline
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            foreach (var entity in entities)
            {
                world.Get<LocalTransform2D>(entity).Translation.X += 0.1f;
                world.Get<TextLabel>(entity).Color.A *= 0.999f;
            }

            Step();
        }));
    }

    // Lights and the look

    [Fact]
    public void LightsLightTheirLayerTheirMaskAndTheirZ()
    {
        var world = _tree.World;
        var glow = ResourceHandle.Of(Texture2D.FromPixels(64, 64, new byte[64 * 64 * 4]));
        var picture = ResourceHandle.Of(Texture2D.FromPixels(4, 4, new byte[64]));
        var at = new LocalTransform2D(new Vector2(100, 100));
        world.Spawn(at, new CanvasLight(glow) { ZMin = 5 });
        world.Spawn(at, new CanvasLight(glow) { LightMask = 2 });
        world.Spawn(at, new CanvasLight(glow) { Layer = 3, Energy = 2f });
        world.Spawn(at, new CanvasLight(glow) { Enabled = false });
        world.Spawn(new LocalTransform2D(new Vector2(-500, 0)), new CanvasLight(glow));
        world.Spawn(at, new Sprite(picture));
        world.Spawn(at, new Sprite(picture), new DrawOrder(5));
        world.Spawn(at, new Sprite(picture), new DrawOrder(6), new CanvasLook { LightMask = 3 });
        world.Spawn(at, new Sprite(picture), new DrawOrder { Layer = 3, Z = 5 });
        Step();
        Assert.Equal(3, _server.Frame.Lights.Count);
        Assert.Equal([0u, 1u, 3u, 4u], _server.Frame.Batches.Select(batch => batch.LightMask));
        Assert.Equal(2f, _server.Frame.Lights[2].Color.W);
    }

    [Fact]
    public void TheTextureOfALightIsAroundItsEntity()
    {
        var world = _tree.World;
        var glow = ResourceHandle.Of(Texture2D.FromPixels(64, 32, new byte[64 * 32 * 4]));
        world.Spawn(new LocalTransform2D(new Vector2(100, 50)), new CanvasLight(glow) { Scale = 2f, Offset = new Vector2(8, 0), Color = new Color(1f, 0.5f, 0.25f, 0.5f), Energy = 2f });
        world.Spawn(new LocalTransform2D(new Vector2(100, 50)), new CameraView2D { Zoom = new Vector2(2f) }); // at 200, 150 of the window
        world.Spawn(new LocalTransform2D(new Vector2(100, 50)), new Sprite(glow));
        Step();
        var light = Assert.Single(_server.Frame.Lights);
        Vector2 Uv(float x, float y) => new(light.MatrixX.X * x + light.MatrixX.Y * y + light.MatrixX.Z, light.MatrixY.X * x + light.MatrixY.Y * y + light.MatrixY.Z);
        Assert.Equal(new Vector2(0.5f), Uv(216, 150));
        Assert.Equal(new Vector2(0f, 0.5f), Uv(216 - 128, 150)); // 64 pixels, twice as large, seen twice as large
        Assert.Equal((new Vector4(1f, 0.5f, 0.25f, 1f), (uint)Light2DBlendMode.Add), (light.Color, light.Blend));
    }

    [Fact]
    public void AFrameHasSoManyLightsAndSoManyTexturesOfThem()
    {
        var world = _tree.World;
        Texture2D Glow() => Texture2D.FromPixels(8, 8, new byte[256]);
        var (one, two) = (Glow(), Glow());
        world.Spawn(new LocalTransform2D(new Vector2(100, 100)), new Sprite(ResourceHandle.Of(one)));
        var lights = new List<Entity>();
        for (var i = 0; i < CanvasFrame.MaxLights + 2; i++)
            lights.Add(world.Spawn(new LocalTransform2D(new Vector2(100 + i, 100)), new CanvasLight(ResourceHandle.Of(i % 2 == 0 ? one : two))));
        Step();
        Assert.Equal((CanvasFrame.MaxLights, uint.MaxValue), (_server.Frame.Lights.Count, Assert.Single(_server.Frame.Batches).LightMask));
        Assert.Equal([one, two], _server.Frame.LightTextures);

        foreach (var light in lights)
            world.Get<CanvasLight>(light).Texture = ResourceHandle.Of(Glow());
        Step();
        Assert.Equal((CanvasFrame.MaxLightTextures, CanvasFrame.MaxLightTextures), (_server.Frame.Lights.Count, _server.Frame.LightTextures.Count));
        foreach (var light in lights)
            world.Get<LocalTransform2D>(light).Translation.X = -500; // off the screen they take no place
        world.Get<LocalTransform2D>(lights[^1]).Translation.X = -2; // the edge of it is seen
        Step();
        Assert.Single(_server.Frame.Lights);
    }

    [Fact]
    public void TheProfileOfTheEnvironmentTintsLayer0AndIsPostProcessed()
    {
        var world = _tree.World;
        world.SetResource(new SceneEnvironment { Canvas = new CanvasProfile { Modulate = new Color(0.5f, 0.6f, 0.7f), GlowIntensity = 0.5f, MaxLayer = 1 } });
        var picture = ResourceHandle.Of(Texture2D.FromPixels(4, 4, new byte[64]));
        foreach (var layer in new[] { 0, 1, 2 })
            world.Spawn(new LocalTransform2D(new Vector2(100, 100)), new Sprite(picture), new DrawOrder { Layer = layer });
        Step();
        Assert.Equal([new Vector4(0.5f, 0.6f, 0.7f, 1f), Vector4.One, Vector4.One], _server.Frame.Batches.Select(batch => batch.CanvasModulate));
        Assert.Equal((true, 0.5f), (_server.Frame.Post.Enabled, _server.Frame.Post.GlowIntensity));
        Assert.Equal(2, _server.Frame.Passes[^1].PostSplit);
        world.Resource<SceneEnvironment>()!.Canvas!.Enabled = false;
        Step();
        Assert.False(_server.Frame.Post.Enabled);
    }

    [Fact]
    public void OnlyTheLayersOfTheProfileArePostProcessed()
    {
        var world = _tree.World;
        var picture = ResourceHandle.Of(Texture2D.FromPixels(4, 4, new byte[64]));
        foreach (var layer in new[] { -1, 0, 1 })
            world.Spawn(new LocalTransform2D(new Vector2(100, 100)), new Sprite(picture), new DrawOrder { Layer = layer });
        Step();
        Assert.Equal((false, -1), (_server.Frame.Post.Enabled, _server.Frame.Passes[^1].PostSplit));

        var profile = new CanvasProfile { Saturation = 0.5f, VignetteStrength = 0.3f };
        world.SetResource(new SceneEnvironment { Canvas = profile });
        Step();
        Assert.Equal((3, 2), (_server.Frame.Batches.Count, _server.Frame.Passes[^1].PostSplit)); // the layers −1 and 0 are
        Assert.Equal((0.5f, 0.3f), (_server.Frame.Post.Saturation, _server.Frame.Post.VignetteStrength));
        profile.Saturation = 0.25f;
        Step();
        Assert.Equal(0.25f, _server.Frame.Post.Saturation);
    }

    [Fact]
    public void ASceneHoldsDrawingsLightsAndTheLook()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>
        {
            ["Bar"] = world.Spawn(new LocalTransform2D(), new Drawing(ResourceHandle.Of<CanvasDrawing>(new PolygonDrawing { Polygon = s_house, Color = Colors.Red }))),
            ["Lamp"] = world.Spawn(new LocalTransform2D(), new CanvasLight { Energy = 2f, Layer = 1, BlendMode = Light2DBlendMode.Sub }),
        };
        var scene = EntityScene.FromWorld(world, ids, new SceneEnvironment { Canvas = new CanvasProfile { Modulate = Colors.Blue, Saturation = 0.5f } });
        using var other = new World();
        var read = EntityScene.Parse(scene.ToJson()).Spawn(other);
        var polygon = Assert.IsType<PolygonDrawing>(other.Read<Drawing>(read["Bar"]).Picture.Value);
        Assert.Equal(s_house, polygon.Polygon);
        Assert.Equal(Colors.Red, polygon.Color);
        Assert.Equal(world.Read<CanvasLight>(ids["Lamp"]), other.Read<CanvasLight>(read["Lamp"]));
        var canvas = other.Resource<SceneEnvironment>()!.Canvas!;
        Assert.Equal((Colors.Blue, 0.5f), (canvas.Modulate, canvas.Saturation));
    }

}
