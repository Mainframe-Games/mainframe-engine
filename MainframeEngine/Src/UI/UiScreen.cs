using System.Drawing;
using System.Numerics;
using MainframeEngine.UI.Rml;

namespace MainframeEngine;

/// <summary>How a <see cref="UiLayer"/> maps RCSS <c>dp</c> units to framebuffer pixels.</summary>
public enum UiScaleMode
{
    /// <summary>
    /// The game's UI scale (default): <see cref="UiServer.Scaling"/>, from project.mfproj's <c>ui</c> section — a 1080p
    /// reference that grows with the window in game projects, <see cref="Dpi"/> in the editor and engine subclasses
    /// (ADR 0181).
    /// </summary>
    Project,

    /// <summary>1 dp = the display's pixels per point (2 on Retina): documents look the same size on every display.</summary>
    Dpi,

    /// <summary>1 dp = 1 framebuffer pixel.</summary>
    Pixels,

    /// <summary>
    /// 1 dp = framebuffer size / <see cref="UiScreen.ReferenceResolution"/> (the smaller axis ratio): a layout authored
    /// for the reference resolution scales with the window and always fits it. <see cref="Project"/> with the project's
    /// <c>ui</c> settings does this for every layer at once.
    /// </summary>
    ReferenceResolution,
}

/// <summary>
/// One RmlUi context over the window (or its <see cref="Region"/>), with its place among the others: what a <see cref="UiLayer"/> node and the
/// <see cref="Ecs.UiPage"/> of an entity are shown on. Higher ones draw on top and see input first.
/// </summary>
public sealed class UiScreen : IUiContextHost
{
    private readonly List<UiView> _views = [];
    private int _layer;
    private bool _visible = true;

    internal UiScreen()
    {
    }

    /// <summary>What it is called in the log.</summary>
    public string Name { get; internal set; } = "";

    /// <summary>The node that has it; null for an entity's.</summary>
    internal UiLayer? Node { get; init; }

    /// <summary>Draw and input order.</summary>
    public int Layer
    {
        get => _layer;
        set
        {
            if (_layer == value)
                return;
            _layer = value;
            Server?.SortScreens();
        }
    }

    /// <summary>A hidden one is neither updated, drawn nor given input.</summary>
    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value)
                return;
            _visible = value;
            HasPointer = false;
            if (!value && Context is { IsDisposed: false } context)
                context.ProcessMouseLeave();
        }
    }

    /// <summary>
    /// The window rectangle (framebuffer pixels) it is laid out in, drawn into and clipped to, and takes the
    /// mouse from — a split-screen player's view, an editor preview; null (default) is the whole window. Can change every
    /// frame.
    /// </summary>
    public Rectangle? Region { get; set; }

    /// <summary>The layer's context has the mouse (a <see cref="Region"/> layer only gets moves inside its region, or while it drags).</summary>
    internal bool HasPointer { get; set; }

    /// <summary>How <c>dp</c> maps to pixels.</summary>
    public UiScaleMode ScaleMode { get; set; } = UiScaleMode.Project;

    /// <summary>The resolution that <see cref="UiScaleMode.ReferenceResolution"/> is for (dp).</summary>
    public Vector2 ReferenceResolution { get; set; } = new(1920, 1080);

    /// <summary>Replaces <see cref="UiServer.Scaling"/> for this <see cref="UiScaleMode.Project"/> screen. Null uses the server's.</summary>
    public UiScaling? Scaling { get; set; }

    /// <summary>Its context while the server has it.</summary>
    public RmlContext? Context { get; internal set; }

    /// <summary>The UI server that has it.</summary>
    public UiServer? Server { get; internal set; }

    /// <summary>The documents on it.</summary>
    public IReadOnlyList<UiView> Views => _views;

    List<UiView> IUiContextHost.Views => _views;

    void IUiContextHost.OnLoaded(UiView view)
    {
    }

    /// <summary>A visible document on it is modal: lower screens and the game get no input.</summary>
    public bool HasModalView
    {
        get
        {
            foreach (var view in _views)
                if (view.IsLoaded && view.Modal && view.Visible)
                    return true;
            return false;
        }
    }

    /// <summary>
    /// The dp ratio for this layer laid out at <paramref name="framebuffer"/> pixels (the framebuffer, or its region) with
    /// <paramref name="pixelScale"/> pixels per point, using its server's <see cref="UiServer.Scaling"/> (constant pixel
    /// size outside a tree).
    /// </summary>
    public float ComputeDpRatio(Vector2 framebuffer, float pixelScale) =>
        ComputeDpRatio(framebuffer, pixelScale, Server?.Scaling ?? UiScaling.ConstantPixelSize, Server?.UserScale ?? 1f);

    /// <summary>
    /// The dp ratio with <paramref name="projectScaling"/> as the game's UI scale (<see cref="UiScaleMode.Project"/>) and
    /// <paramref name="userScale"/> as the player's (<see cref="UiServer.UserScale"/>; ignored by <see cref="UiScaleMode.Pixels"/>
    /// layers and with <see cref="IgnoreUserScale"/>).
    /// </summary>
    public float ComputeDpRatio(Vector2 framebuffer, float pixelScale, UiScaling projectScaling, float userScale)
    {
        var ratio = ComputeDpRatio(framebuffer, pixelScale, projectScaling);
        return IgnoreUserScale || ScaleMode == UiScaleMode.Pixels || !(userScale > 0f) ? ratio : MathF.Max(0.01f, ratio * userScale);
    }

    /// <summary>
    /// The layer keeps its size whatever the player's <see cref="UiServer.UserScale"/> (not serialized): the developer
    /// overlay sets it. Default false.
    /// </summary>
    public bool IgnoreUserScale { get; set; }

    /// <summary>The dp ratio with <paramref name="projectScaling"/> as the game's UI scale (<see cref="UiScaleMode.Project"/>), without the player's scale.</summary>
    public float ComputeDpRatio(Vector2 framebuffer, float pixelScale, UiScaling projectScaling) => ScaleMode switch
    {
        UiScaleMode.Project => (Scaling ?? projectScaling).ComputeDpRatio(framebuffer, pixelScale),
        UiScaleMode.Pixels => 1f,
        UiScaleMode.ReferenceResolution when ReferenceResolution.X > 0 && ReferenceResolution.Y > 0 =>
            MathF.Max(0.01f, MathF.Min(framebuffer.X / ReferenceResolution.X, framebuffer.Y / ReferenceResolution.Y)),
        _ => MathF.Max(0.01f, pixelScale),
    };
}
