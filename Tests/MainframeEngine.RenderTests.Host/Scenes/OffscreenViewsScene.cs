using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// Views into a texture that entities have drawn (ADR 0399). <c>--count 0</c>: a room with a running character, through the camera of the window. <c>--count 1</c>: the window's
/// camera is on the other side, and an <see cref="OffscreenView"/> of the first camera fills the window, for the same picture. <c>--count 2</c>: a room with a screen that shows
/// the room, a map of the canvas in a corner, and in the other the character out of a world of its own, on nothing.
/// </summary>
public sealed class OffscreenViewsScene(HostOptions host) : RenderTestGame(host)
{
    private static readonly Color s_clear = new(0.2f, 0.3f, 0.4f);
    private readonly OffscreenView _view = new(host.Width, host.Height) { ClearColor = s_clear };

    protected override void LoadScene()
    {
        Renderer.SetClearColor(s_clear.R, s_clear.G, s_clear.B);
        var world = Tree.World;
        world.SetResource(new SceneEnvironment { AmbientEnergy = 0.4f });
        var floor = world.Spawn(new LocalTransform(), MeshOf(new PlaneMesh { Size = new Vector2(8f) }, 200, 190, 170));
        world.Get<MeshInstance>(floor).CastsShadows = false;
        world.Spawn(new LocalTransform(new Vector3(-1.4f, 0.5f, 0f)), MeshOf(new BoxMesh { Size = Vector3.One }, 200, 60, 50));
        world.Spawn(new LocalTransform(new Vector3(0f, 1.5f, -2.5f)), MeshOf(new BoxMesh { Size = new Vector3(8f, 3f, 0.2f) }, 90, 130, 170));
        world.Spawn(LookingAt(new Vector3(2f, 5f, 3f), Vector3.Zero), new DirectionalLightSource { Shadow = new LightShadow { Casts = false } });
        Character(world, new Vector3(0.4f, 0f, 0.5f));

        var seen = LookingAt(new Vector3(0.5f, 1.8f, 4.5f), new Vector3(0f, 0.9f, 0f));
        var beside = LookingAt(new Vector3(4f, 2.5f, 3f), new Vector3(0f, 0.8f, 0f));
        if (Host.Count == 0)
        {
            world.Spawn(seen, new CameraView { Fov = 55f });
            return;
        }

        var corner = new Vector2(Host.Width, Host.Height);
        world.Spawn(beside, new CameraView { Fov = 55f });
        world.Spawn(seen, new CameraView { Fov = 55f }, new RendersTo(ResourceHandle.Of(_view)));
        if (Host.Count == 1)
        {
            world.Spawn(new LocalTransform2D(), new Sprite(ResourceHandle.Of(_view.Texture)) { Centered = false }, new DrawOrder { Layer = 1 });
            return;
        }

        world.Spawn(LookingAt(new Vector3(-1.4f, 1.8f, 1.5f), new Vector3(-3.4f, 1.6f, -0.5f)), // a screen that is in its own picture
            new MeshInstance(ResourceHandle.Of<Mesh>(new QuadMesh { Size = new Vector2(1.6f, 0.9f) }),
                ResourceHandle.Of<Material>(new StandardMaterial3D { ShadingMode = ShadingMode.Unshaded, CullMode = CullMode.Disabled, AlbedoTexture = _view.Texture })));

        // The canvas: marks around the middle, two of them in a group that is half gone, and the map of them in the corner.
        var dot = ResourceHandle.Of(Texture2D.FromPixels(1, 1, [255, 255, 255, 255]));
        world.Spawn(new LocalTransform2D(), new CameraView2D { AnchorMode = Camera2DAnchorMode.FixedTopLeft });
        world.Spawn(new LocalTransform2D(new Vector2(200, 40), 0f, new Vector2(20)), new Sprite(dot) { Color = new Vector4(1, 0, 0, 1) });
        var group = world.Spawn(new LocalTransform2D(new Vector2(240, 40)), default(GlobalTransform2D), new SpriteGroup { Color = new Color(1, 1, 1, 0.5f) });
        world.Spawn(new LocalTransform2D(Vector2.Zero, 0f, new Vector2(20)), default(GlobalTransform2D), new Parent(group), new Sprite(dot) { Color = new Vector4(0, 1, 0, 1) });
        world.Spawn(new LocalTransform2D(new Vector2(10, 10), 0f, new Vector2(20)), default(GlobalTransform2D), new Parent(group), new Sprite(dot) { Color = new Vector4(0, 0, 1, 1) });
        var map = new OffscreenView(80, 60) { ClearColor = new Color(0.1f, 0.1f, 0.1f) };
        world.Spawn(new LocalTransform2D(new Vector2(225, 45)), new CameraView2D { Zoom = new Vector2(0.8f) }, new RendersTo(ResourceHandle.Of(map)));
        world.Spawn(new LocalTransform2D(new Vector2(4)), new Sprite(ResourceHandle.Of(map.Texture)) { Centered = false }, new DrawOrder { Layer = 1 });

        var item = new OffscreenView(100, 140) { TransparentBackground = true };
        item.World.SetResource(new SceneEnvironment { AmbientEnergy = 0.6f });
        item.World.Spawn(LookingAt(new Vector3(0f, 1.1f, 3f), new Vector3(0f, 0.9f, 0f)), new CameraView { Fov = 45f });
        item.World.Spawn(LookingAt(new Vector3(1f, 3f, 3f), Vector3.Zero), new DirectionalLightSource { Shadow = new LightShadow { Casts = false } });
        Character(item.World, Vector3.Zero);
        world.Spawn(new RendersTo(ResourceHandle.Of(item)));
        world.Spawn(new LocalTransform2D(corner - new Vector2(104, 144)), new Sprite(ResourceHandle.Of(item.Texture)) { Centered = false }, new DrawOrder { Layer = 1 });
    }

    private static void Character(World world, Vector3 at)
    {
        var model = ResourceLoader.Load<PackedScene>(SkinnedScene.CharacterPath);
        var character = model.Entities.Spawn(world);
        foreach (var entity in character.All)
        {
            if (!world.Has<Parent>(entity) && world.Has<LocalTransform>(entity))
                world.Get<LocalTransform>(entity).Translation = at;
            if (world.Has<Animator>(entity))
                world.Get<Animator>(entity).Clip = "run";
        }
    }

    private static MeshInstance MeshOf(Mesh mesh, int r, int g, int b) => new(ResourceHandle.Of(mesh),
        ResourceHandle.Of<Material>(new StandardMaterial3D { AlbedoColor = System.Drawing.Color.FromArgb(255, r, g, b) }));

    private static LocalTransform LookingAt(Vector3 from, Vector3 to)
    {
        Matrix4x4.Invert(Matrix4x4.CreateLookAt(from, to, Vector3.UnitY), out var place);
        return new LocalTransform(from, Quaternion.CreateFromRotationMatrix(place));
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
    }

    protected override void DisposeScene()
    {
    }
}
