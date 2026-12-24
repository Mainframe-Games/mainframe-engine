using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Localization;
using MainframeEngine.Tests.Localization;
using MainframeEngine.Tests.Scene;

namespace MainframeEngine.Tests.Ecs;

/// <summary>Labels of entities (docs/ui/labels-of-entities.md): what the renderer gets of them, texts from systems, 0 B a frame.</summary>
[Collection(nameof(LocalizationState))]
public sealed class TextLabelTests : IDisposable
{
    private readonly SceneTree _tree = new();

    private World World => _tree.World;

    private ReadOnlySpan<EntityLabels.Row> Rows
    {
        get
        {
            _tree.Tick(new GameTime { DeltaTime = 1f / 60f });
            var rows = _tree.Root.World3D.EntityLabels!.Rows;
            foreach (ref readonly var row in rows)
                row.Label.Sync(); // as the renderer does
            return rows;
        }
    }

    public void Dispose() => _tree.Shutdown();

    private static LocalTransform At(float x) => new(new Vector3(x, 0, 0));

    private static readonly Font Lato = Font.FromData(File.ReadAllBytes(ContentPaths.Resolve("Assets/UI/fonts/LatoLatin-Regular.ttf")));

    private EntityLabels.Row Lay(string text, LabelStyle style)
    {
        World.Despawn(World.Query<TextLabel>());
        World.Spawn(At(0f), new TextLabel(text, ResourceHandle.Of(style)));
        return Rows[0];
    }

    // The bounds of the text's or the outline's glyphs, around the entity.
    private static Aabb Bounds(in EntityLabels.Row row, bool outline = false)
    {
        var bounds = Aabb.Empty;
        foreach (var glyph in row.Label.Run.Glyphs)
        {
            if (glyph.Outline == outline)
                bounds = bounds.Merge(new Aabb(new Vector3(glyph.Rect.X, glyph.Rect.Y, 0), new Vector3(glyph.Rect.Z, glyph.Rect.W, 0)));
        }

        return bounds;
    }

    [Fact]
    public void TheEnginesLatoIsTheDefaultFontAndASpaceHasNoGlyph()
    {
        Assert.Equal(Bounds(Lay("Hello", new LabelStyle { Font = Lato, OutlineSize = 0 })), Bounds(Lay("Hello", new LabelStyle { OutlineSize = 0 })));
        Assert.True(Lay(" ", new LabelStyle()).Label.Run.Glyphs.IsEmpty);
    }

    [Fact]
    public void TheOutlineComesFirstAndSurroundsTheText()
    {
        var row = Lay("Dusty Nell", new LabelStyle { OutlineSize = 14 });
        var glyphs = row.Label.Run.Glyphs.ToArray();
        var first = Array.FindIndex(glyphs, static glyph => !glyph.Outline);
        Assert.True(first > 0);
        Assert.All(glyphs[first..], static glyph => Assert.False(glyph.Outline));
        var (text, outline) = (Bounds(row), Bounds(row, outline: true));
        Assert.True(outline.Min.X < text.Min.X && outline.Max.X > text.Max.X);
        Assert.True(outline.Min.Y < text.Min.Y && outline.Max.Y > text.Max.Y);
        Assert.Equal(text.Merge(outline), row.Label.Run.Bounds);
    }

    [Fact]
    public void TheTextIsCentredUnlessAlignedToASide()
    {
        const string text = "Dusty Nell";
        const float pixel = 0.01f;
        LabelStyle Style(HorizontalAlignment horizontal, VerticalAlignment vertical, Vector2 offset = default) => new()
        {
            Font = Lato,
            PixelSize = pixel,
            OutlineSize = 0,
            HorizontalAlignment = horizontal,
            VerticalAlignment = vertical,
            Offset = offset,
        };

        var width = Lato.GetStringSize(text, fontSize: 32).X * pixel;
        var centred = Bounds(Lay(text, Style(HorizontalAlignment.Center, VerticalAlignment.Center)));
        Assert.InRange(centred.Center.X, -2 * pixel, 2 * pixel);
        Assert.InRange(centred.Size.X, width * 0.9f, width * 1.05f); // glyph ink inside the advance

        var topLeft = Bounds(Lay(text, Style(HorizontalAlignment.Left, VerticalAlignment.Top)));
        Assert.InRange(topLeft.Min.X, -pixel, 3 * pixel); // starts at the entity
        Assert.True(topLeft.Max.Y <= pixel, $"{topLeft}"); // and hangs below it

        var bottomRight = Bounds(Lay(text, Style(HorizontalAlignment.Right, VerticalAlignment.Bottom)));
        Assert.InRange(bottomRight.Max.X, -3 * pixel, pixel);
        Assert.True(bottomRight.Min.Y >= -pixel, $"{bottomRight}"); // sits on it

        var moved = Bounds(Lay(text, Style(HorizontalAlignment.Right, VerticalAlignment.Bottom, new Vector2(10, 20)))); // pixels, +Y up
        Assert.Equal(bottomRight.Min.X + 10 * pixel, moved.Min.X, 4);
        Assert.Equal(bottomRight.Min.Y + 20 * pixel, moved.Min.Y, 4);
    }

    [Fact]
    public void LinesStackDownwardsAndWrapInsideTheWidth()
    {
        var plain = new LabelStyle { Font = Lato, PixelSize = 0.01f, OutlineSize = 0, LineSpacing = 4 };
        var one = Lay("Wide line here", plain).Label.Run.Bounds;
        var row = Lay("Wide line here\nab", plain);
        Assert.Equal(["Wide line here", "ab"], row.Label.Run.Lines);
        var two = row.Label.Run.Bounds;
        Assert.Equal(one.Size.X, two.Size.X, 3); // as wide as its widest line
        Assert.True(two.Size.Y > one.Size.Y + Lato.GetHeight(32) * 0.006f, $"{two.Size.Y} vs {one.Size.Y}");
        Assert.Equal(0f, two.Center.X, 1);

        const string count = "one two three four five six";
        var wrapped = new LabelStyle { Font = Lato, Autowrap = AutowrapMode.Word, Width = Lato.GetStringSize("one two three", fontSize: 32).X + 1 };
        Assert.Equal(["one two three", "four five six"], Lay(count, wrapped).Label.Run.Lines);
        wrapped.Uppercase = true; // wider capitals wrap again
        var lines = Lay(count, wrapped).Label.Run.Lines;
        Assert.True(lines.Count > 2);
        Assert.Equal("ONE TWO THREE FOUR FIVE SIX", string.Join(' ', lines));
        wrapped.Autowrap = AutowrapMode.Off;
        Assert.Single(Lay(count, wrapped).Label.Run.Lines);
    }

    [Fact]
    public void TheStyleReachesTheRendererAndLooksRebuildNoGlyphs()
    {
        var style = new LabelStyle { PixelSize = 0.01f };
        World.Spawn(At(2f), new TextLabel("Tag", ResourceHandle.Of(style)));
        var row = Rows[0];
        Assert.Equal(new Vector3(2f, 0, 0), row.Model.Translation);
        Assert.Equal((0f, false, false, true, 0, -1), (row.Look.FixedPixelSize, row.Look.Cutout, row.Look.NoDepthTest, row.Look.DoubleSided, row.Look.Priority, row.Look.OutlinePriority));
        var version = row.Label.Run.Version;

        (style.FixedSize, style.AlphaCut, style.NoDepthTest, style.TextRenderPriority) = (true, SpriteAlphaCut.Discard, true, 3);
        (style.Billboard, style.IgnoreExposure) = (BillboardMode.FixedY, true);
        row = Rows[0];
        Assert.Equal((0.01f, true, true, 3), (row.Look.FixedPixelSize, row.Look.Cutout, row.Look.NoDepthTest, row.Look.Priority));
        Assert.Equal((BillboardMode.FixedY, true), (row.Look.Billboard, row.Look.IgnoreExposure));
        Assert.Equal(version, row.Label.Run.Version);
        style.FontSize = 40;
        Assert.NotEqual(version, Rows[0].Label.Run.Version);
    }

    [Fact]
    public void AStyleRoundTripsThroughAScene()
    {
        var style = new LabelStyle
        {
            FontSize = 64,
            OutlineSize = 14,
            OutlineColor = new Color(1f, 0.5f, 0.25f, 0.75f),
            Billboard = BillboardMode.FixedY,
            NoDepthTest = true,
            IgnoreExposure = true,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        using var world = new World();
        world.Spawn(At(0f), new TextLabel("Dusty Nell", ResourceHandle.Of(style)));
        using var loaded = new World();
        var label = loaded.Read<TextLabel>(Assert.Single(EntityScene.Parse(EntityScene.FromWorld(world).ToJson()).Spawn(loaded).All.ToArray()));
        Assert.Equal("Dusty Nell", label.Text.ToString());
        var copy = label.Style.Value!;
        Assert.Equal((64, 14, style.OutlineColor), (copy.FontSize, copy.OutlineSize, copy.OutlineColor));
        Assert.Equal((BillboardMode.FixedY, true, true), (copy.Billboard, copy.NoDepthTest, copy.IgnoreExposure));
        Assert.Equal((VerticalAlignment.Bottom, HorizontalAlignment.Center), (copy.VerticalAlignment, copy.HorizontalAlignment));
        Assert.False(new LabelStyle().IgnoreExposure); // off by default (ADR 0257)
    }

    [Fact]
    public void FixedSizeScalesTheModelSoOneMeshPixelIsOneScreenPixel()
    {
        // A 90° vertical field over 200 px: at depth 10 one pixel is 2·10·tan(45°)/200 = 0.1 world units.
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 2, 1f, 0.1f, 100f);
        var pixelScale = LodSelection.PixelScale(projection, 200);
        var model = Matrix4x4.CreateTranslation(0, 0, -10);
        var scaled = Billboard.FixedSize(model, 0.005f, Matrix4x4.Identity, pixelScale, perspective: true);
        Assert.Equal(0.1f / 0.005f, scaled.M11, 3);
        Assert.Equal(new Vector3(0, 0, -10), scaled.Translation);

        // Twice as far, twice the scale; orthographic views ignore the depth.
        var far = Billboard.FixedSize(Matrix4x4.CreateTranslation(0, 0, -20), 0.005f, Matrix4x4.Identity, pixelScale, perspective: true);
        Assert.Equal(2 * scaled.M11, far.M11, 3);
        var ortho = Billboard.FixedSize(model, 0.005f, Matrix4x4.Identity, 20f, perspective: false);
        Assert.Equal(1f / 20f / 0.005f, ortho.M11, 3);
    }

    [Fact]
    public void ASystemSaysWhatALabelShows()
    {
        var label = World.Spawn(At(0f), new TextLabel("Door"));
        var texts = World.Resource<LabelTexts>();
        Assert.Equal(["Door"], Rows[0].Label.Run.Lines);
        texts[label] = "25";
        Assert.Equal(["25"], Rows[0].Label.Run.Lines);
        var version = Rows[0].Label.Run.Version;
        texts[label] = "25";
        Assert.Equal(version, Rows[0].Label.Run.Version);
        texts[label] = null;
        Assert.Equal(["Door"], Rows[0].Label.Run.Lines);

        texts[label] = "";
        Assert.Equal(0, Rows.Length);
        World.Despawn(label);
        Assert.Equal(0, Rows.Length);
        Assert.Equal(0, texts.Count); // gone with it
    }

    [Fact]
    public void TheTextFollowsTheLocale()
    {
        using var locales = new LocaleFixture();
        locales.AddCatalog("de", LocaleFixture.OneOther, "msgid \"Door\"\nmsgstr \"Tür\"\n");
        locales.Use("en");
        var label = World.Spawn(At(0f), new TextLabel("Door"));
        Assert.Equal(["Door"], Rows[0].Label.Run.Lines);
        Tr.SetLocale("de");
        _tree.Root.PropagateLocaleChanged(); // the engine does it
        Assert.Equal(["Tür"], Rows[0].Label.Run.Lines);
        World.Resource<LabelTexts>()[label] = "Door";
        Assert.Equal(["Door"], Rows[0].Label.Run.Lines); // as it is
    }

    [Fact]
    public void TheAlphaFadesTheOutlineAndAtZeroNothingIsDrawn()
    {
        var label = World.Spawn(At(0f), new TextLabel("Hit") { Color = new Color(1f, 0f, 0f, 0.5f) }, new VisibilityRange(0f, 30f));
        var row = Rows[0];
        Assert.Equal((new Vector4(1f, 0f, 0f, 0.5f), new Vector4(0f, 0f, 0f, 0.5f)), (row.Look.Color, row.Look.OutlineColor));
        Assert.Equal((0f, 30f), (row.Begin, row.End));
        World.Get<TextLabel>(label).Color.A = 0f;
        Assert.Equal(0, Rows.Length);
    }

    [Fact]
    public void CopiesHaveLabelsOfTheirOwn()
    {
        var one = World.Spawn(At(0f), new TextLabel("One"));
        _ = Rows;
        var two = World.Spawn(At(1f), World.Read<TextLabel>(one)); // the slot number comes along
        World.Resource<LabelTexts>()[two] = "Two";
        var rows = Rows;
        Assert.Equal(["One", "Two"], new[] { rows[0].Label.Run.Lines[0], rows[1].Label.Run.Lines[0] }.Order());
    }

    [Fact]
    public void AThousandMovingLabelsAllocateNothing()
    {
        var style = ResourceHandle.Of(new LabelStyle { OutlineSize = 0 });
        for (var i = 0; i < 1000; i++)
            World.Spawn(At(i), new TextLabel("Npc", style));
        _ = Rows;
        Assert.Equal(0, AllocationGate.SmallestWindow(() =>
        {
            foreach (var chunk in World.Query<LocalTransform>())
            {
                foreach (ref var place in chunk.Column<LocalTransform>())
                    place.Translation.X += 0.1f;
            }

            _ = Rows;
        }));
    }
}
