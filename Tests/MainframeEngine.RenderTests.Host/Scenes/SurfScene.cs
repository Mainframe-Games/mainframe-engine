using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// A beach with a <see cref="Surf"/> in an <see cref="Ocean"/> (ADR 0449), from above the waterline with a still camera: waves come from the left, and only the water
/// moves. For what the depth and motion of the simulated water tell an upscaler. <c>surf-tracks</c> has the ground be sand, presses a ball into it on the dry beach and one
/// in the water, and reads the dents back: the waves take only the second, and the first keeps its place until the camera is far away.
/// </summary>
public sealed class SurfScene(HostOptions host, bool tracks = false) : RenderTestGame(host)
{
    private const float Radius = 0.1f;
    private const float Sink = 0.05f;

    private static readonly Vector3 s_dry = new(9f, 0f, 3f);
    private static readonly Vector3 s_wet = new(-2f, 0f, 3f);
    private static readonly Vector3 s_eye = new(-3f, 8f, 5f);

    private readonly (float Dry, float Wet)[] _dents = new (float, float)[5];
    private ReadbackCallback<float>? _read;
    private int _reads;
    private Entity _camera;
    private Entity _surf;
    private uint _frame;

    protected override void LoadScene()
    {
        var data = TerrainData.Create(TerrainProfile.Realistic, 64, 0.5f, 16);
        data.CollisionMode = TerrainCollisionMode.None;
        data.SetHeightsFrom((x, z) => 5f + 0.09f * (x - 32f) + 0.1f * MathF.Sin(z * 0.4f)); // the sea is at 5, the waterline in the middle
        var world = World;
        world.Spawn(new LocalTransform(new Vector3(-32f, -5f, -32f)), new Terrain(ResourceHandle.Of(data),
            tracks ? ResourceHandle.Of<Material>(new TerrainSplatMaterial3D { LayerTextureSize = 4, Layers = [new TerrainLayer { Name = "Sand", Porosity = 1f }] }) : default));
        world.Spawn(new LocalTransform(Vector3.Zero), new Ocean());
        _surf = world.Spawn(new LocalTransform(Vector3.Zero), new Surf { Size = 48f, Cells = 192, StepsPerTick = 2 });

        var towards = Quaternion.CreateFromRotationMatrix(Matrix4x4.CreateRotationX(-1.0f));
        _camera = world.Spawn(new LocalTransform(s_eye, towards), new CameraView { Fov = 50f, Far = 2000f });
        world.Spawn(new LocalTransform(Vector3.Zero, Quaternion.CreateFromYawPitchRoll(0.6f, -0.9f, 0f)), new DirectionalLightSource { Energy = 1.2f });
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (++_frame == 60 && World.Resource<Surfs>().Of(_surf) is not { Steps: > 0 })
            Fail("the water of the surf does not run");
        if (tracks)
            Tread();
    }

    private void Tread()
    {
        var surfs = World.Resource<Surfs>();
        if (_frame is >= 80 and < 100)
        {
            Press(s_dry);
            Press(s_wet);
        }

        switch (_frame)
        {
            case 99 or 260 or 330 or 420:
                _read ??= Read;
                surfs.TracksOf(_surf)!.Heights.ReadbackAsync(0, SurfTracks.Cells * SurfTracks.Cells, _read);
                break;
            case 270: // the square moves, and what is still in it stays
                World.Get<LocalTransform>(_camera).Translation = s_eye + new Vector3(6f, 0f, -4f);
                break;
            case 340: // further than the square is wide
                World.Get<LocalTransform>(_camera).Translation = s_eye + new Vector3(60f, 0f, 0f);
                break;
            case 380:
                World.Get<LocalTransform>(_camera).Translation = s_eye;
                break;
            case 430:
                Expect(0, "a ball leaves a dent", _dents[0].Dry is > -Sink - 0.01f and < -Sink + 0.02f);
                Expect(1, "the dent on the dry sand stays", _dents[1].Dry < -Sink + 0.025f);
                Expect(2, "the water takes the other", MathF.Abs(_dents[2].Wet) < 0.01f);
                Expect(2, "the dent stays when the square moves", _dents[2].Dry == _dents[1].Dry);
                Expect(3, "it goes when the camera does", _dents[3].Dry == 0f);
                break;
        }

        void Press(Vector3 place)
        {
            World.Resource<Terrains>().TryGetHeight(place.X, place.Z, out var ground);
            var middle = place with { Y = ground + Radius - Sink };
            surfs.Press(middle, middle, Radius);
        }

        void Expect(int read, string what, bool holds)
        {
            if (!holds)
                Fail($"not so: {what} (dry {_dents[read].Dry:F4} m, wet {_dents[read].Wet:F4} m, read {read} of {_reads})");
        }
    }

    private void Read(ReadOnlySpan<float> heights) =>
        _dents[_reads++] = (heights[SurfTracks.IndexOf(s_dry.X, s_dry.Z)], heights[SurfTracks.IndexOf(s_wet.X, s_wet.Z)]);

    protected override void DisposeScene()
    {
    }
}
