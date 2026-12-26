using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// A beach with a <see cref="Surf"/> in an <see cref="Ocean"/> (ADR 0449), from above the waterline with a still camera: waves come from the left, and only the water
/// moves. For what the depth and motion of the simulated water tell an upscaler.
/// </summary>
public sealed class SurfScene(HostOptions host) : RenderTestGame(host)
{
    private Entity _surf;
    private uint _frame;

    protected override void LoadScene()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 64, 0.5f, 16);
        data.CollisionMode = TerrainCollisionMode.None;
        data.SetHeightsFrom((x, z) => 5f + 0.09f * (x - 32f) + 0.1f * MathF.Sin(z * 0.4f)); // the sea is at 5, the waterline in the middle
        var world = World;
        world.Spawn(new LocalTransform(new Vector3(-32f, -5f, -32f)), new Terrain(ResourceHandle.Of(data)));
        world.Spawn(new LocalTransform(Vector3.Zero), new Ocean());
        _surf = world.Spawn(new LocalTransform(Vector3.Zero), new Surf { Size = 48f, Cells = 192, StepsPerTick = 2 });

        var towards = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateRotationX(-1.0f));
        world.Spawn(new LocalTransform(new Vector3(-3f, 8f, 5f), towards), new CameraView { Fov = 50f, Far = 2000f });
        world.Spawn(new LocalTransform(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(0.6f, -0.9f, 0f)), new DirectionalLightSource { Energy = 1.2f });
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (++_frame == 60 && World.Resource<Surfs>().Of(_surf) is not { Steps: > 0 })
            Fail("the water of the surf does not run");
    }

    protected override void DisposeScene()
    {
    }
}
