using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>#728: in every frame a mesh that was hidden so far takes the place of the last one, as the levels of a terrain do when the camera comes near.</summary>
public sealed class HiddenMeshesScene(HostOptions host) : RenderTestGame(host)
{
    private const int FirstShown = 40, Count = 160; // four are prepared in a frame: all of them before the first is shown
    private readonly Entity[] _boxes = new Entity[Count];

    protected override void LoadScene()
    {
        World.SetResource(new SceneEnvironment { AmbientEnergy = 0.5f });
        World.Spawn(new LocalTransform(new Vector3(0f, 10f, 0f), Quaternion.CreateFromYawPitchRoll(0.5f, -1f, 0f)), new DirectionalLightSource());
        World.Spawn(new LocalTransform(new Vector3(0f, 0f, 20f)), new CameraView { Fov = 60f, Far = 50f });
        for (var i = 0; i < Count; i++)
            _boxes[i] = World.Spawn(new LocalTransform(new Vector3(i % 16 - 7.5f, i / 16 - 4.5f, 0f)),
                new MeshInstance(ResourceHandle.Of<Mesh>(new BoxMesh { Size = new Vector3(0.5f) })) { Visible = false });
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        var next = (int)gameTime.FrameCount - FirstShown;
        if (next >= 0 && next < Count)
            World.Get<MeshInstance>(_boxes[next]).Visible = true;
        if (next >= 1 && next < Count)
            World.Get<MeshInstance>(_boxes[next - 1]).Visible = false;
    }

    protected override void DisposeScene()
    {
    }
}
