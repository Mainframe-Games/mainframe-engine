using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>A camera flies up a slope on which another kind of plant grows every few metres, in a world with so many multimeshes that none is on the GPU before it is near.</summary>
public sealed class PlantsComeNearScene(HostOptions host) : RenderTestGame(host)
{
    private const int Kinds = 14, KindMeters = 8;
    private const float Rise = 0.1f; // metres up for each along
    private const float Step = 0.5f; // the camera's, a frame
    private Entity _camera;
    private long _uploadedBefore;

    protected override void LoadScene()
    {
        World.SetResource(new SceneEnvironment { AmbientEnergy = 0.5f });
        World.Spawn(new LocalTransform(new Vector3(0f, 10f, 0f), Quaternion.CreateFromYawPitchRoll(0.5f, -1f, 0f)), new DirectionalLightSource());
        _camera = World.Spawn(new LocalTransform(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(-MathF.PI / 2f, 0f, 0f)), new CameraView { Fov = 60f, Far = 60f });

        var data = TerrainData.Create(TerrainProfile.Realistic, 128, 1f, 16);
        data.SetHeightsFrom(static (x, _) => x * Rise);
        data.CollisionMode = TerrainCollisionMode.None;
        data.FoliageTypes = [.. Enumerable.Range(0, Kinds).Select(static i => new FoliageType
        {
            Mesh = new BoxMesh { Size = new Vector3(0.2f, 0.5f + 0.05f * i, 0.2f) },
            Material = new StandardMaterial3D { Roughness = 0.5f + 0.02f * i },
            HeightMin = i * KindMeters * Rise,
            HeightMax = (i + 1) * KindMeters * Rise,
            CullDistance = 16f,
            ThinBand = 4f,
        })];
        World.Spawn(LocalTransform.Identity, new Terrain(ResourceHandle.Of(data)));

        var box = new MultiMesh { Mesh = new BoxMesh(), Transforms = [Transform3D.Identity] };
        for (var i = 0; i <= EntityMultiMeshes.AllAtOnce; i++)
            World.Spawn(new LocalTransform(new Vector3(0f, -1000f, 0f)), new MultiMeshInstance(ResourceHandle.Of(box)) { CastsShadows = false });
        Move(0);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = (int)gameTime.FrameCount;
        Move(frame);
        if (frame == Host.AllocationWarmupFrames)
            _uploadedBefore = (long)Vulkan.Uploads.TotalUploadedBytes;
        if (frame == Host.AllocationWarmupFrames + 40 && (long)Vulkan.Uploads.TotalUploadedBytes - _uploadedBefore < 40 * Step * 10 * MeshInstanceData.Size)
            Fail($"{(long)Vulkan.Uploads.TotalUploadedBytes - _uploadedBefore} bytes of plants were uploaded: none came near");
    }

    private void Move(int frame)
    {
        var x = Math.Min(frame * Step, 120f);
        World.Get<LocalTransform>(_camera).Translation = new Vector3(x, x * Rise + 1.5f, 64f);
    }

    protected override void DisposeScene()
    {
    }
}
