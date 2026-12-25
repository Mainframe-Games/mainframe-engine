using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>Has a <see cref="ToolCanvas"/> drawn into a picture that the tool's documents show as <c>engine://name</c>. It has a world of its own: nothing of the game knows of it. From <see cref="ToolShell.AddView"/>.</summary>
/// <param name="shell">The tool.</param>
/// <param name="name">What documents call the picture.</param>
internal sealed class ToolView(ToolShell shell, string name)
{
    private readonly OffscreenView _view = new(16, 16) { UpdateMode = SubViewportUpdateMode.Disabled };
    private ToolCanvas? _canvas;
    private Entity _entity;

    /// <summary>What documents call it.</summary>
    public string Name => name;

    /// <summary>Where nothing is drawn.</summary>
    public System.Drawing.Color Background { get; init; } = System.Drawing.Color.FromArgb(255, 27, 29, 35);

    /// <summary>What it shows; null for nothing.</summary>
    public ToolCanvas? Canvas => _canvas;

    /// <summary>The picture is drawn and can be put in a document.</summary>
    public bool IsShown { get; private set; }

    /// <summary>Draws a canvas anew this frame, at a size in dp. Without a size, the picture stays as it was.</summary>
    public void Show(ToolCanvas canvas, Vector2 size)
    {
        if (shell.Tree is not { } tree || size.X < 1f || size.Y < 1f)
        {
            Pause();
            return;
        }

        var scale = shell.PixelScale;
        (_view.Width, _view.Height) = ((int)MathF.Round(size.X * scale), (int)MathF.Round(size.Y * scale));
        (canvas.PixelScale, canvas.ViewSize) = (scale, size);
        canvas.QueueRedraw();
        if (!ReferenceEquals(canvas, _canvas))
        {
            var world = _view.World;
            if (_entity.IsNull)
                _entity = world.Spawn(new LocalTransform2D(Vector2.Zero), new Drawing());
            world.Get<Drawing>(_entity).Picture = ResourceHandle.Of<CanvasDrawing>(canvas);
            world.PropagateTransforms();
            _canvas = canvas;
        }

        var viewport = _view.Viewport;
        viewport.SetSize(new Vector2(_view.Width, _view.Height));
        _view.UpdateMode = SubViewportUpdateMode.Always;
        if (IsShown)
            return;
        (viewport.Disable3D, viewport.ClearColor) = (true, Background);
        viewport.CanvasEntities ??= new CanvasEntities(_view.World);
        viewport.DrawFor(tree);
        tree.Servers.Get<UiServer>()?.RegisterTexture(name, _view);
        IsShown = true;
    }

    /// <summary>Does not draw it any more until it is shown again; the picture stays.</summary>
    public void Pause() => _view.UpdateMode = SubViewportUpdateMode.Disabled;

    /// <summary>Takes the picture away.</summary>
    internal void Release()
    {
        if (!IsShown)
            return;
        IsShown = false;
        shell.Tree?.Servers.Get<UiServer>()?.UnregisterTexture(name);
        _view.Viewport.DrawFor(null);
    }
}
