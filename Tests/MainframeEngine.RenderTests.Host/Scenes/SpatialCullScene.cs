using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// Issue #262: an opaque spatial shader with <c>[cull(Cull.Disabled)]</c> draws, picks and shadows its back faces. Four
/// quads in a row in front of a dark wall, each wound clockwise as the camera sees it (its back face towards the camera
/// and the sun):
/// <list type="number">
/// <item><c>spatial_two_sided.slang</c> as the node's material override (red);</item>
/// <item>the same shader as the mesh surface's own material, as a game builds an <see cref="ArrayMesh"/> (red);</item>
/// <item>a <see cref="StandardMaterial3D.DoubleSided"/> standard material (green);</item>
/// <item>the control: a single-sided standard material, culled in every pass.</item>
/// </list>
/// Self-checks picks at the quads' centres (the object-ID pass): the first three, and the wall behind the control.
/// </summary>
public sealed class SpatialCullScene(HostOptions host) : ShadowSceneBase(host)
{
    public const uint PickFrame = 3, CheckFrame = 12, Frame = 14;

    /// <summary>The quads' centres in the frame, as fractions of its width (all at half its height).</summary>
    public static readonly float[] QuadX = [0.2f, 0.4f, 0.6f, 0.8f];

    private const float CameraDistance = 6f;
    private readonly List<(string What, Task<PickResult> Task, Node Expected)> _picks = [];
    private readonly MeshInstance3D[] _quads = new MeshInstance3D[4];
    private MeshInstance3D _wall = null!;
    private bool _checked;

    protected override bool HasSky => false;

    protected override void Build(Node3D scene)
    {
        Camera.Position = new Vector3(0, 0, CameraDistance);
        Camera.LookAt(Vector3.Zero);
        // From the camera's side: the light sees the quads' back faces too, and their shadows fall down and right.
        scene.AddChild(Sun(new Vector3(0.2f, -0.4f, -1f), energy: 1.2f));
        _wall = new MeshInstance3D
        {
            Name = "Wall",
            Position = new Vector3(0, 0, -2f),
            RotationDegrees = new Vector3(90, 0, 0),
            Mesh = new PlaneMesh { Size = new Vector2(20, 20) },
            MaterialOverride = Plain(30, 40, 70),
        };
        scene.AddChild(_wall);

        var shader = Shader.Load(ContentPaths.Resolve("Assets/Shaders/spatial_two_sided.slang"));
        var doubleSided = Plain(60, 200, 80);
        doubleSided.DoubleSided = true;
        var width = 2f * CameraDistance * MathF.Tan(Camera.Fov * MathF.PI / 360f) * 4f / 3f; // the default 4:3 frame
        for (var i = 0; i < QuadX.Length; i++)
        {
            _quads[i] = new MeshInstance3D
            {
                Name = $"Quad{i}",
                Position = new Vector3((QuadX[i] - 0.5f) * width, 0, 0),
                Mesh = ClockwiseQuad(0.5f, i == 1 ? new ShaderMaterial { Shader = shader } : null),
                MaterialOverride = i switch
                {
                    0 => new ShaderMaterial { Shader = shader },
                    2 => doubleSided,
                    3 => Plain(230, 230, 230),
                    _ => null,
                },
            };
            scene.AddChild(_quads[i]);
        }
    }

    // A quad in the XY plane facing −Z, away from the camera: clockwise on screen, its normal pointing away too.
    private static ArrayMesh ClockwiseQuad(float half, Material? material)
    {
        Vector3[] positions = [new(-half, -half, 0), new(half, -half, 0), new(-half, half, 0), new(half, half, 0)];
        var normals = Enumerable.Repeat(-Vector3.UnitZ, 4).ToArray();
        Vector2[] uvs = [new(0, 1), new(1, 1), new(0, 0), new(1, 0)];
        var mesh = new ArrayMesh();
        mesh.AddSurface(new MeshSurface(positions, normals, uvs, [0, 2, 1, 1, 2, 3], material));
        return mesh;
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount == PickFrame)
        {
            var extent = Vulkan.SwapchainExtent;
            for (var i = 0; i < _quads.Length; i++)
            {
                var expected = i == 3 ? _wall : _quads[i]; // the control is culled in the ID pass too
                _picks.Add(($"quad {i}", Servers.Render!.PickAsync((int)(QuadX[i] * extent.Width), (int)(extent.Height / 2)), expected));
            }
        }

        if (gameTime.FrameCount == CheckFrame)
        {
            _checked = true;
            foreach (var (what, task, expected) in _picks)
            {
                if (!task.IsCompletedSuccessfully)
                    Fail($"pick '{what}' did not complete ({task.Status})");
                else if (task.Result.Entity != Shown[expected])
                    Fail($"pick '{what}': expected {expected.Name}, got {task.Result.Entity} (id {task.Result.ObjectId})");
            }
        }
    }

    protected override void DisposeScene()
    {
        if (!_checked)
            Fail($"the picking self-check did not run (frame {CheckFrame})");
    }
}
