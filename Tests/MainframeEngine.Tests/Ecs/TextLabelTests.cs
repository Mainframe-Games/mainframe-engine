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

    [Fact]
    public void ALabelIsLaidOutAsTheNode()
    {
        var node = new Label3D { Text = "Dusty Nell\nInn", FontSize = 24, OutlineSize = 4, Offset = new Vector2(3, 5) };
        node.SyncGlyphs();
        World.Spawn(At(2f), new TextLabel("Dusty Nell\nInn", ResourceHandle.Of(LabelStyle.From(node))));
        var rows = Rows;
        Assert.Equal(1, rows.Length);
        Assert.Equal(node.Run.Glyphs.ToArray(), rows[0].Label.Run.Glyphs.ToArray());
        Assert.Equal(node.Look with { ObjectId = 0 }, rows[0].Look with { ObjectId = 0 });
        Assert.Equal(new Vector3(2f, 0, 0), rows[0].Model.Translation);
        node.Free();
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
    public void TheTextOfANodeAndOfAnEntityFollowsTheLocale()
    {
        using var locales = new LocaleFixture();
        locales.AddCatalog("de", LocaleFixture.OneOther, "msgid \"Door\"\nmsgstr \"Tür\"\n");
        locales.Use("en");
        var node = new Label3D { Text = "Door" };
        _tree.Root.AddChild(node);
        var label = World.Spawn(At(0f), new TextLabel("Door"));
        Assert.Equal(["Door"], node.GetLines());
        Assert.Equal(["Door"], Rows[0].Label.Run.Lines);
        Tr.SetLocale("de");
        _tree.Root.PropagateLocaleChanged(); // the engine does it
        Assert.Equal(["Tür"], node.GetLines());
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
