using System.Globalization;
using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.RenderTests.Host;
using MainframeEngine.Tests.TestAssets;

namespace MainframeEngine.Tests.Scene;

/// <summary>A model read once becomes entities and nodes (ADR 0402): the same ones that its nodes convert to.</summary>
/// <remarks>Needs the Assimp native library.</remarks>
[Collection(nameof(SerialResources))]
public sealed class ModelPartTests
{
    [Theory]
    [InlineData("Assets/Models/Character/" + SkinnedCharacter.File)]
    [InlineData("Assets/Models/TestModel/test_model.gltf")]
    public void AFileGivesTheEntitiesThatItsNodesConvertTo(string path)
    {
        var settings = new ModelImportSettings { Scale = 0.5f };
        var converted = NodeTwins.Convert(ModelImporter.ImportNodes(path, settings), out var problems);

        Assert.Empty(problems);
        Assert.Equal(Describe(converted!), Describe(ModelImporter.ImportEntities(path, settings)));
    }

    [Fact]
    public void PartsOfEveryKindGiveTheEntitiesThatTheirNodesConvertTo()
    {
        var scene = Cart().ToEntities(out var numbers);
        var made = new Dictionary<Node, ModelPart>();
        var converted = NodeTwins.Convert(Cart().ToNodes(made), out var problems);

        Assert.Empty(problems);
        Assert.Equal(Describe(converted!), Describe(scene));
        Assert.Equal(numbers.Count, made.Count);
        var text = Describe(scene);
        Assert.Contains(text, static line => line.StartsWith("Lid: AnimationTarget Animator=Cart", StringComparison.Ordinal));
        Assert.Contains(text, static line => line.StartsWith("Body: Skinned Skeleton=Rig", StringComparison.Ordinal));
        Assert.Contains(text, static line => line.StartsWith("Cart: Animator", StringComparison.Ordinal) && line.Contains("Skeleton=Rig", StringComparison.Ordinal));
    }

    [Fact]
    public void NamesAreMadeUniqueUnderAPartAndFitForAPath()
    {
        var root = new ModelPart(ModelPartKind.Place, "Root");
        string[] names = ["Box", "Box", "Box2", "a/b:c", ".."];
        var parts = names.Select(static name => new ModelPart(ModelPartKind.Place, name)).ToArray();
        foreach (var part in parts)
            root.Add(part);

        Assert.Equal("Box Box2 Box3 a_b_c _", string.Join(' ', root.Children.Select(static part => part.Name)));
        Assert.Equal("Box Box2 Box3 a_b_c _", string.Join(' ', root.ToNodes().Children.Select(static node => node.Name)));
        parts[2].Rename("Box");
        Assert.Equal("Box3", parts[2].Name);
        parts[0].Add(new ModelPart(ModelPartKind.Place, "Deep"));
        Assert.Equal("Box/Deep", root.PathTo(parts[0].Children[0]));
        root.Remove(parts[0]);
        Assert.Null(root.PathTo(parts[0].Children[0]));
    }

    // A cart with a lid that clips move, drawn by a skinned body with a lamp on its head.
    private static ModelPart Cart()
    {
        var cart = new ModelPart(ModelPartKind.Place, "Cart") { Scale = new Vector3(2f) };
        var lid = new ModelPart(ModelPartKind.Mesh, "Lid") { Mesh = new BoxMesh(), Position = new Vector3(0f, 1f, 0f) };
        lid.Add(new ModelPart(ModelPartKind.Place, "Lid")); // a name that is taken elsewhere: a path
        cart.Add(lid);
        var rig = new ModelPart(ModelPartKind.Skeleton, "Rig")
        {
            Rig = new Rig { BoneNames = ["Hips", "Head"], BoneParents = [-1, 0], BoneRests = [Transform3D.Identity, Transform3D.Identity] },
        };
        cart.Add(rig);
        var lamp = new ModelPart(ModelPartKind.Attachment, "HeadAttachment") { Bone = "Head" };
        lamp.Add(new ModelPart(ModelPartKind.Mesh, "Lamp") { Mesh = new BoxMesh() });
        rig.Add(lamp);
        var skinned = new ArrayMesh();
        skinned.AddSurface(new MeshSurface([Vector3.Zero, Vector3.UnitX, Vector3.UnitY], [], [], [0, 1, 2]) { Joints = new int[12], Weights = [Vector4.UnitX, Vector4.UnitX, Vector4.UnitX] });
        rig.Add(new ModelPart(ModelPartKind.Mesh, "Body") { Mesh = skinned, Skin = new Skin() });
        var open = new MainframeEngine.Animation { ResourceName = "open", Length = 1f };
        open.Tracks.Add(new Position3DTrack { Path = "Lid", Times = [0f], Values = [Vector3.UnitY] });
        open.Tracks.Add(new Rotation3DTrack { Path = "Lid", Times = [0f], Values = [Quaternion.Identity] });
        open.Tracks.Add(new Rotation3DTrack { Path = "Rig", Bone = "Hips", Times = [0f], Values = [Quaternion.Identity] });
        open.Tracks.Add(new Position3DTrack { Path = "Gone", Times = [0f], Values = [Vector3.UnitY] });
        cart.Add(new ModelPart(ModelPartKind.Clips, "AnimationPlayer")
        {
            Libraries = [new AnimationLibrary { Animations = [open] }, new AnimationLibrary { ResourceName = "more", Animations = [open] }],
        });
        return cart;
    }

    // A line per component of each entity, with the names of entities, and numbers short enough to be the same after a detour through a matrix.
    private static List<string> Describe(EntityScene scene)
    {
        using var world = new World();
        var entities = scene.Spawn(world);
        var lines = new List<string>();
        foreach (var entity in entities.All)
        {
            foreach (var component in WorldInspector.Describe(world, entity).OrderBy(static it => it.Name, StringComparer.Ordinal))
            {
                var fields = component.Fields.Select(field => $"{field.Name}={(field.Entity.IsNull ? Short(field.Value) : entities.NameOf(field.Entity))}");
                lines.Add($"{entities.NameOf(entity)}: {component.Name} {string.Join(' ', fields)}");
            }
        }

        return lines;
    }

    private static string Short(string value) => string.Join(' ', value.Split(' ').Select(static word =>
        float.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? (MathF.Round(number, 3) + 0f).ToString(CultureInfo.InvariantCulture) : word));
}
