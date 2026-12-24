using System.Numerics;
using MainframeEngine.Ecs;
using Silk.NET.Maths;

namespace MainframeEngine.Cli.ContactSheet;

/// <summary>The renderer could not start (no display, no Vulkan device): <c>mfe anim render</c> exits 1.</summary>
internal sealed class RenderUnavailableException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// Renders the cells of a contact sheet (G1.17): a hidden window the size of a cell, the model on a lit ground under a
/// procedural sky, posed with <see cref="ClipSampler"/> and seen from each view's camera in turn, one frame capture per cell.
/// </summary>
internal sealed class ContactSheetRenderer : Engine
{
    private const float FieldOfView = 12f;
    private const float Elevation = 12f; // the three-quarter camera's, degrees

    private readonly EntityScene _model;
    private readonly int _skeletonNumber;
    private readonly Animation _clip;
    private readonly NodePath _skeletonPath;
    private readonly HumanoidRig _rig;
    private readonly ContactSheetLayout _layout;
    private readonly bool _flat;
    private readonly List<(int View, int Frame)> _cells;
    private readonly Dictionary<(int View, int Frame), FrameCapture> _captures = [];
    private SkeletonPose _skeleton = null!;
    private Transform3D _skeletonPlace;
    private Entity _camera;
    private int _index;
    private int _settled;
    private bool _waiting;
    private float _groundY;
    private float _height;
    private Vector3 _forward;
    private Vector3 _left;

    private ContactSheetRenderer(EntityScene model, int skeletonNumber, Animation clip, NodePath skeletonPath, HumanoidRig rig, ContactSheetLayout layout, bool flat)
        : base(Options(layout))
    {
        _model = model;
        _skeletonNumber = skeletonNumber;
        _clip = clip;
        _skeletonPath = skeletonPath;
        _rig = rig;
        _layout = layout;
        _flat = flat;
        _cells = [.. layout.Cells()];
    }

    /// <summary>
    /// Renders every cell of <paramref name="layout"/>. <paramref name="skeletonNumber"/> says which entity of
    /// <paramref name="model"/> has the skeleton; <paramref name="rig"/> has the same bones.
    /// </summary>
    public static IReadOnlyDictionary<(int View, int Frame), FrameCapture> Render(EntityScene model, int skeletonNumber, Animation clip, NodePath skeletonPath,
        HumanoidRig rig, ContactSheetLayout layout, bool flat, TextWriter error)
    {
        // The engine logs to stdout, which carries mfe's own output (and --json): its warnings and errors go to stderr instead.
        var sink = new ErrorSink(error);
        var consoleWasOn = Log.RemoveSink(Log.ConsoleSink);
        Log.AddSink(sink);
        try
        {
            return RenderCells(model, skeletonNumber, clip, skeletonPath, rig, layout, flat);
        }
        finally
        {
            Log.RemoveSink(sink);
            if (consoleWasOn)
                Log.AddSink(Log.ConsoleSink);
        }
    }

    private sealed class ErrorSink(TextWriter error) : ILogSink
    {
        public void Write(in LogEntry entry)
        {
            if (entry.Level is Log.Level.Warning or Log.Level.Error or Log.Level.Fatal)
                lock (error)
                    error.WriteLine($"mfe: render {LogEntry.LevelTag(entry.Level)} {entry.Category}: {entry.Message}");
        }
    }

    private static Dictionary<(int View, int Frame), FrameCapture> RenderCells(EntityScene model, int skeletonNumber, Animation clip, NodePath skeletonPath,
        HumanoidRig rig, ContactSheetLayout layout, bool flat)
    {
        ContactSheetRenderer renderer;
        try
        {
            renderer = new ContactSheetRenderer(model, skeletonNumber, clip, skeletonPath, rig, layout, flat);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new RenderUnavailableException(
                $"mfe anim render needs a GPU and a display (macOS: keep it awake, `caffeinate -u -t 600 &`): {e.Message}. " +
                "`mfe anim describe` and `check` give the numbers without one.", e);
        }

        using (renderer)
        {
            try
            {
                renderer.Run();
            }
            catch (Exception e) when (e is not OutOfMemoryException && renderer._captures.Count == 0)
            {
                throw new RenderUnavailableException($"mfe anim render could not render: {e.Message}", e);
            }

            if (renderer._captures.Count < renderer._cells.Count)
                throw new RenderUnavailableException(
                    $"mfe anim render captured {renderer._captures.Count} of {renderer._cells.Count} cells before the window closed.",
                    new InvalidOperationException("incomplete capture"));
            return renderer._captures;
        }
    }

    private static EngineOptions Options(ContactSheetLayout layout)
    {
        var (width, height) = layout.RenderSize;
        return new EngineOptions
        {
            GameName = "mfe anim render",
            WindowSize = new Vector2D<int>(width, height),
            ContentScale = 1f, // captures are exactly the window size in pixels on any display
            WindowVisible = false,
            EnableFrameCapture = true,
            VSync = false,
            FixedDeltaTime = 1f / 60f,
            MaxFrames = layout.Views.Count * layout.Frames.Count * 12 + 240, // a safety net: never hang
            Audio = new AudioOptions { Device = AudioDeviceMode.Null, BusLayoutPath = null },
            DevOverlayVisible = false,
            Locale = "en",
        };
    }

    protected override void OnLoad()
    {
        base.OnLoad();
        var world = Tree.World;
        world.SetResource(new SceneEnvironment { Sky = new Sky { Mode = SkyEnvironmentType.Procedural } });
        _camera = world.Spawn(new LocalTransform(Vector3.Zero), new CameraView { Fov = FieldOfView, Near = 0.5f, Far = 200f });

        var parts = _model.Spawn(world);
        var grey = ResourceHandle.Of<Material>(new StandardMaterial3D { ShadingMode = ShadingMode.Unshaded, AlbedoColor = System.Drawing.Color.FromArgb(255, 176, 180, 188) });
        foreach (var part in parts.All)
        {
            if (world.Has<Animator>(part))
                world.Remove<Animator>(part);
            if (_flat && world.Has<MeshInstance>(part))
                world.Get<MeshInstance>(part).Material = grey;
        }

        var skeleton = parts.All[_skeletonNumber];
        _skeleton = world.Skeletons.PoseOf(skeleton)!;
        _skeletonPlace = Transform3D.Identity;
        for (var at = skeleton; !at.IsNull; at = world.TryGet<Parent>(at, out var parent) ? parent.Value : default)
            if (world.TryGet<LocalTransform>(at, out var place))
                _skeletonPlace = Transform3D.FromTrs(place.Translation, place.Rotation, place.Scale) * _skeletonPlace;

        // The rest pose gives the ground, the character's height and its facing in world space.
        _groundY = _skeletonPlace.TransformPoint(_rig.ToSkeletonSpace(new Vector3(0, ClipDescriber.Ground(_rig), 0))).Y;
        var top = float.NegativeInfinity;
        for (var i = 0; i < _skeleton.BoneCount; i++)
            top = MathF.Max(top, _skeletonPlace.TransformPoint(_skeleton.GlobalOf(i).Origin).Y);
        _height = MathF.Max(0.1f, (top - _groundY) * 1.08f); // the head's top is above its last bone
        var basis = _skeletonPlace.Basis.GetRotation();
        _forward = Flat(Vector3.Transform(Vector3.Transform(Vector3.UnitZ, _rig.CharacterRotation), basis), Vector3.UnitZ);
        _left = Flat(Vector3.Transform(Vector3.Transform(Vector3.UnitX, _rig.CharacterRotation), basis), Vector3.UnitX);

        var sun = new Vector3(0, 10, 0);
        world.Spawn(LookingAt(sun, sun + Vector3.Normalize(-0.45f * _left - 0.75f * Vector3.UnitY - 0.5f * _forward)),
            new DirectionalLightSource { Color = new Vector3(1f, 0.97f, 0.9f), Energy = 1f });
        var ground = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = System.Drawing.Color.FromArgb(255, 112, 118, 126), Specular = 0.05f };
        world.Spawn(new LocalTransform(new Vector3(0, _groundY, 0)),
            new MeshInstance(ResourceHandle.Of<Mesh>(new PlaneMesh { Size = new Vector2(_height * 40f, _height * 40f) }), ResourceHandle.Of<Material>(ground)));
    }

    private static LocalTransform LookingAt(Vector3 eye, Vector3 target) =>
        new(eye, Transform3D.LookingAt(eye, target, Vector3.UnitY).Basis.GetRotation());

    private static Vector3 Flat(Vector3 direction, Vector3 fallback)
    {
        direction.Y = 0;
        return direction.LengthSquared() > 1e-6f ? Vector3.Normalize(direction) : fallback;
    }

    private protected override void OnHostUpdate(in GameTime gameTime)
    {
        if (_waiting || _index >= _cells.Count)
            return;
        if (_settled == 0)
            PoseCell(_cells[_index]);
        _settled++;
        // A few frames for the pose and the camera to reach the GPU (more for the first: pipelines and shadows warm up).
        if (_settled >= (_index == 0 ? 8 : 3))
        {
            _waiting = true;
            CaptureFrame();
        }
    }

    protected override void OnFrameCaptured(FrameCapture capture)
    {
        _captures[_cells[_index]] = capture;
        _index++;
        _settled = 0;
        _waiting = false;
        if (_index >= _cells.Count)
            Quit(ExitCode.Ok);
    }

    private void PoseCell((int View, int Frame) cell)
    {
        var time = _layout.Frames[cell.Frame].Time;
        _skeleton.Reset();
        ClipSampler.Apply(_clip, _skeleton, _skeletonPath, time);

        var hips = _skeletonPlace.TransformPoint(_skeleton.GlobalOf(_rig.GetRigBone(HumanoidBone.Hips)).Origin);
        var target = new Vector3(hips.X, _groundY + _height * 0.5f, hips.Z);
        var frameHeight = _height * 1.45f;
        var distance = frameHeight * 0.5f / MathF.Tan(FieldOfView * 0.5f * MathF.PI / 180f);
        var direction = _layout.Views[cell.View] switch
        {
            SheetView.Front => _forward,
            SheetView.Side => _left,
            _ => Vector3.Normalize(Vector3.Normalize(_forward + _left) * MathF.Cos(Elevation * MathF.PI / 180f) +
                                   Vector3.UnitY * MathF.Sin(Elevation * MathF.PI / 180f)),
        };
        Tree.World.Set(_camera, LookingAt(target + direction * distance, target));
    }
}
