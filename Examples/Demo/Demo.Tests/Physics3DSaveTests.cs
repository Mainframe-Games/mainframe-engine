using System.Numerics;
using System.Text.Json.Serialization;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>The save slots of Physics 3D: save the crates, change the scene, load them back; old saves migrate.</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class Physics3DSaveTests : SceneTest
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mf-demo-saves").FullName;
    private readonly SaveServer _saves;

    public Physics3DSaveTests()
        : base("physics_3d", static servers => servers.Register(new PhysicsServer3D(new PhysicsSettings3D())))
    {
        _saves = new SaveServer(new LocalSaveStorage(_folder), new SaveOptions(), Tree);
        Servers.Register(_saves);
    }

    public override void Dispose()
    {
        base.Dispose();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private CrateSave Crates => Physics3D.Snapshot(World, this["crates"]);

    private string Status => Panel.Get<string>("status")!;

    private void Select(int slot)
    {
        PanelView.Document.AsElement().QuerySelectorAll("[action=select]")[slot].Click();
        Tick(2);
        Assert.Equal(slot, Panel.Get<int>("selected"));
    }

    [Fact]
    public void SavedCratesComeBackAfterTheSceneChanges()
    {
        Physics3D.Drop(World, this["crates"], new Vector3(2, 5, 1));
        Tick(30);
        Select(1);
        var saved = Crates; // what is written down now: the crates go on moving
        _ = World.Resource<CrateSaves>().Save(World);
        for (var i = 0; i < 600 && Status != "Saved."; i++)
        {
            Tick();
            Thread.Sleep(1);
        }

        Assert.Equal("Saved.", Status);
        Tick(2);
        Assert.Contains("16 crates", PanelView.Document.AsElement().QuerySelectorAll(".save-detail")[1].InnerRml);

        // The scene anew, with the 15 crates of its stack.
        Tree.Show(DemoScenes.ById("basic_3d")!);
        Tree.Show(DemoScenes.ById("physics_3d")!);
        Tick(3);
        Assert.Equal((15, ""), (Crates.Crates.Count, Status));
        Select(1);
        Assert.Equal(LoadStatus.Ok, World.Resource<CrateSaves>().Load(World));
        var loaded = Crates;
        Assert.Equal(saved.Spawned, loaded.Spawned);
        Assert.Equal(saved.Crates, loaded.Crates);
        Assert.Contains(_saves.ListSlots(), s => s.Slot == CrateSaves.SlotNames[1] && s.Description == "16 crates");
    }

    [Fact]
    public void AnEmptySlotSaysSo()
    {
        Select(2);
        Press("load");
        Assert.Equal((15, "This slot is empty."), (Crates.Crates.Count, Status)); // nothing changed
    }

    [Fact]
    public void AVersion1SaveMigratesToTheCurrentSchema()
    {
        // What the first release wrote: the crates only.
        var v1 = new SaveSchema<CrateSaveV1>(V1Json.Default.CrateSaveV1, version: 1);
        var crates = new List<CrateState> { new(new Vector3(0, 3, 0), Quaternion.Identity, Vector3.Zero, 2), new(new Vector3(1, 3, 0), Quaternion.Identity, Vector3.Zero, 1) };
        Assert.Equal(SaveStatus.Ok, _saves.Save(CrateSaves.SlotNames[0], new CrateSaveV1(crates), v1).Status);

        Press("load");
        Assert.Equal("Loaded.", Status);
        Assert.Equal(2, Crates.Spawned); // counted by the migration
        Assert.Equal([2, 1], Crates.Crates.Select(c => c.Color));
    }
}

public sealed record CrateSaveV1(List<CrateState> Crates);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, IncludeFields = true)]
[JsonSerializable(typeof(CrateSaveV1))]
internal sealed partial class V1Json : JsonSerializerContext;
