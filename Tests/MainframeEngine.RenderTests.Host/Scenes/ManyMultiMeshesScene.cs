using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>#728: a camera flies along more multimeshes than are put on the GPU at once, so that some are drawn for the first time in every frame.</summary>
public sealed class ManyMultiMeshesScene(HostOptions host) : RenderTestGame(host)
{
    private const int Count = EntityMultiMeshes.AllAtOnce + 500;
    private const int Start = 30, End = Start + 100; // the frames whose uploads are counted
    private const float Step = 10f; // the camera's, a frame
    private Entity _camera;
    private long _uploaded; // at Start

    protected override void LoadScene()
    {
        World.SetResource(new SceneEnvironment { AmbientEnergy = 0.5f });
        World.Spawn(new LocalTransform(new Vector3(0f, 10f, 0f), Quaternion.CreateFromYawPitchRoll(0.5f, -1f, 0f)), new DirectionalLightSource());
        _camera = World.Spawn(new LocalTransform(new Vector3(0f, 0f, 8f)), new CameraView { Fov = 60f, Far = 20f });
        var boxes = new MultiMesh { Mesh = new BoxMesh { Size = new Vector3(0.5f) }, Transforms = [Transform3D.Identity, Transform3D.FromTrs(Vector3.UnitY, Quaternion.Identity, Vector3.One)] };
        for (var i = 0; i < Count; i++)
            World.Spawn(new LocalTransform(new Vector3(i, 0f, 0f)), new MultiMeshInstance(ResourceHandle.Of(boxes)) { CastsShadows = false }); // a shadow that may be seen counts as drawn
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var frame = (int)gameTime.FrameCount;
        World.Get<LocalTransform>(_camera).Translation.X = frame * Step;
        if (frame == Start)
            _uploaded = (long)Vulkan.Uploads.TotalUploadedBytes;
        var expected = (End - Start - 2) * (long)Step * 2 * MeshInstanceData.Size;
        if (frame == End && (long)Vulkan.Uploads.TotalUploadedBytes - _uploaded < expected)
            Fail($"{(long)Vulkan.Uploads.TotalUploadedBytes - _uploaded} bytes of instances were uploaded, not {expected}: the multimeshes were on the GPU before they were seen");
    }

    protected override void DisposeScene()
    {
    }
}
