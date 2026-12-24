using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using MainframeEngine.Ecs;
using Silk.NET.Input;

namespace MainframeEngine.DevTools;

/// <summary>
/// Edit mode (docs/tools/edit-mode.md, ADR 0317): a developer flies around a running game and selects what is in it. The game gets no input meanwhile. Whether
/// its time goes on is another switch: opening holds it (<see cref="SceneTree.Hold"/>), and it can be played and stepped from here.
/// </summary>
[SuppressMessage("Performance", "CA1812", Justification = "The engine makes it, by name.")]
internal sealed class EditMode : IEngineTool
{
    /// <summary>Under the dev overlay, over everything of the game.</summary>
    public const int LayerOrder = DevOverlay.LayerOrder - 1;

    // A second click this near to the first, in window points, means the same thing.
    private const float SameSpot = 3f;

    private static readonly Vector4 BoxColor = new(1f, 0.62f, 0.11f, 1f);

    private readonly SceneTree _tree;
    private readonly bool[] _keys = new bool[(int)Key.Menu + 1];
    private EditPanels? _panels;
    private bool _closeRequested;

    // What the game had, to give back.
    private bool _wasHeld;
    private float _timeScale;
    private ICamera? _cameraOverride;

    private Vector2 _mouse;
    private PickHandle _pick;
    private Vector2 _pickedAt;
    private Vector2 _lastPickedAt = new(float.NaN);
    private Entity _lastHit;

    public EditMode(SceneTree tree)
    {
        _tree = tree;
        Entities = new EntityList(tree);
        Inspector = new Inspector(tree) { Follow = Select };
    }

    public bool IsOpen { get; private set; }

    public EditCamera Camera { get; } = new();

    public EntityList Entities { get; }

    /// <summary>The components of the selected entity.</summary>
    public Inspector Inspector { get; }

    /// <summary>The entity that is selected, or <see cref="Entity.Null"/>.</summary>
    public Entity Selected => Entities.Selected;

    /// <summary>The game's time goes on.</summary>
    public bool IsPlaying => !_tree.IsHeld;

    /// <summary>The right mouse button is down: the mouse looks around and the keys fly.</summary>
    public bool IsLooking { get; private set; }

    /// <summary>Its document; null until it was opened once.</summary>
    internal UiView? View => _panels?.View;

    public void Open()
    {
        if (IsOpen)
            return;
        IsOpen = true;
        _closeRequested = false;
        (_wasHeld, _timeScale, _cameraOverride) = (_tree.IsHeld, _tree.TimeScale, _tree.Root.CameraOverride);
        _tree.Hold();
        if (!_tree.Input.DevicesIgnored)
            _tree.Input.ReleaseAll(); // the keys that are down are let go of in here
        _tree.Input.MouseModeOverride = MouseMode.Visible;
        _tree.WindowFocusChanged += OnFocusChanged;
        Camera.StartFrom(_tree.Root);
        _tree.Root.CameraOverride = Camera.View;
        _panels ??= new EditPanels(this, _tree);
        _panels.Screen.Visible = true;
        _tree.Servers.Get<UiServer>()?.ToolLayer = LayerOrder;
        Entities.Invalidate();
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        LetGo();
        _pick = default;
        _tree.WindowFocusChanged -= OnFocusChanged;
        _tree.Input.MouseModeOverride = null;
        _tree.Root.CameraOverride = _cameraOverride;
        _tree.TimeScale = _timeScale;
        _panels?.Screen.Visible = false;
        _tree.Servers.Get<UiServer>()?.ToolLayer = null;
        if (_wasHeld)
            _tree.Hold();
        else
            _tree.Release();
    }

    /// <summary>Closes it at the next update: for the buttons in its own document.</summary>
    public void RequestClose() => _closeRequested = true;

    /// <summary>Lets the game's time go on, or holds it.</summary>
    public void TogglePlay()
    {
        if (IsPlaying)
            _tree.Hold();
        else
            _tree.Release();
    }

    /// <summary>Holds the game, after one more fixed step.</summary>
    public void Step() => _tree.Hold(1);

    public void SetTimeScale(float scale) => _tree.TimeScale = scale;

    /// <summary>Selects an entity, and shows where it is in the list.</summary>
    public void Select(Entity entity) => Entities.Select(entity);

    /// <summary>Moves the camera so that the selected entity fills the view.</summary>
    public void FrameSelection()
    {
        if (_tree.WorldOrNull is { } world && EntityBox.TryGet(world, Selected, _tree.Root.World3D.OriginCell, out var place, out var box))
            Camera.Frame(box.IsEmpty ? new Aabb(place.Translation - new Vector3(0.5f), place.Translation + new Vector3(0.5f)) : box.Transform(place));
    }

    public void Update(float delta)
    {
        if (_closeRequested)
        {
            Close();
            return;
        }

        _tree.Frames.Request(); // a game that draws on demand draws every frame meanwhile
        TakePick();
        if (IsLooking)
            Camera.Fly(FlyDirection(), IsDown(Key.ShiftLeft, Key.ShiftRight), delta);
        Entities.Update(delta);
        Inspector.Update(Selected, delta);
        _panels?.Update();
        DrawSelection();
    }

    public void HandleInput(InputEvent inputEvent)
    {
        if (IsLooking && inputEvent is InputEventMouseMotion look)
        {
            Camera.Look(look.Relative);
            return;
        }

        if (inputEvent is InputEventKey { Pressed: false } released)
            SetKey(released.Key, false); // also when the document has the focus by now
        if (Inspector.HasMouse && inputEvent is InputEventMouseMotion drag)
        {
            Inspector.Drag(drag.Position.X, IsDown(Key.ShiftLeft, Key.ShiftRight) ? 0.1f : IsDown(Key.ControlLeft, Key.ControlRight) ? 10f : 1f);
            return;
        }

        if (Inspector.IsTyping && inputEvent is InputEventKey or InputEventText)
        {
            Type(inputEvent);
            return;
        }

        var taken = _tree.Servers.Get<UiServer>()?.HandleInput(inputEvent) == true;
        switch (inputEvent)
        {
            case InputEventMouseMotion motion:
                _mouse = motion.Position;
                break;
            case InputEventMouseButton { Pressed: false, Button: MouseButton.Right }:
                StopLooking();
                break;
            case InputEventMouseButton { Pressed: false } up:
                _panels?.BlurButton();
                if (up.Button == MouseButton.Left)
                    Inspector.Release();
                break;
            case InputEventMouseButton { Pressed: true } button when !taken:
                _mouse = button.Position;
                _panels?.Blur();
                Inspector.EndTyping();
                if (button.Button == MouseButton.Right)
                    StartLooking();
                else if (button.Button == MouseButton.Left)
                    Pick(button.Position);
                break;
            case InputEventMouseWheel wheel when IsLooking || (!taken && _panels?.IsUnderMouse != true): // RmlUi takes only what scrolls an element
                Camera.ChangeSpeed(wheel.Delta.Y);
                break;
            case InputEventKey { Pressed: true } key when !taken:
                var repeated = IsDown(key.Key);
                SetKey(key.Key, true);
                if (!repeated)
                    Press(key.Key);
                break;
            case InputEventKey { Pressed: true, Key: Key.Escape }:
                _panels?.Blur(); // out of a text field
                break;
        }
    }

    private void Type(InputEvent inputEvent)
    {
        if (inputEvent is InputEventText text)
            Inspector.Type(text.Character);
        else if (inputEvent is InputEventKey { Pressed: true } key)
            Inspector.TypeKey(key.Key);
    }

    private void Press(Key key)
    {
        if (IsLooking)
            return; // the keys fly
        var command = IsDown(Key.ControlLeft, Key.ControlRight) || IsDown(Key.SuperLeft, Key.SuperRight);
        switch (key)
        {
            case Key.Z when command && IsDown(Key.ShiftLeft, Key.ShiftRight):
            case Key.Y when command:
                Inspector.Redo();
                break;
            case Key.Z when command:
                Inspector.Undo();
                break;
            case Key.Space:
                TogglePlay();
                break;
            case Key.Period:
                Step();
                break;
            case Key.F:
                FrameSelection();
                break;
            case Key.Escape when !Selected.IsNull:
                Select(Entity.Null);
                break;
            case Key.Escape:
                RequestClose();
                break;
        }
    }

    // Right, up and forward of the camera, each from -1 to 1.
    private Vector3 FlyDirection() => new(
        Axis(Key.A, Key.D),
        Axis(Key.Q, Key.E),
        Axis(Key.S, Key.W));

    private float Axis(Key negative, Key positive) => (IsDown(positive) ? 1f : 0f) - (IsDown(negative) ? 1f : 0f);

    private bool IsDown(Key key) => (uint)key < (uint)_keys.Length && _keys[(int)key];

    private bool IsDown(Key left, Key right) => IsDown(left) || IsDown(right);

    private void SetKey(Key key, bool down)
    {
        if ((uint)key < (uint)_keys.Length)
            _keys[(int)key] = down;
    }

    private void StartLooking()
    {
        IsLooking = true;
        _tree.Input.MouseModeOverride = MouseMode.Captured;
    }

    private void StopLooking()
    {
        if (!IsLooking)
            return;
        IsLooking = false;
        _tree.Input.MouseModeOverride = MouseMode.Visible;
    }

    private void LetGo()
    {
        StopLooking();
        Array.Clear(_keys);
    }

    // A key that is released in another window is not heard of here.
    private void OnFocusChanged(bool focused)
    {
        if (!focused)
            LetGo();
    }

    // ── Selecting ──────────────────────────────────────────────────────────────

    private void Pick(Vector2 point)
    {
        if (_tree.Servers.Render is not { } render)
            return;
        var pixel = point * _tree.Root.PointScale;
        (_pick, _pickedAt) = (render.RequestPick((int)pixel.X, (int)pixel.Y), point);
    }

    private void TakePick()
    {
        if (!_pick.IsValid || _tree.Servers.Render is not { } render || !render.TryGetPickResult(_pick, out var result))
            return;
        _pick = default;
        SelectHit(result.Entity, _pickedAt);
    }

    /// <summary>Selects what is under the mouse. Clicking the same thing in the same place again goes up to what it is attached to, and from the top back down.</summary>
    internal void SelectHit(Entity hit, Vector2 at)
    {
        var again = hit == _lastHit && !hit.IsNull && Vector2.Distance(at, _lastPickedAt) <= SameSpot;
        (_lastHit, _lastPickedAt) = (hit, at);
        Select(again && _tree.WorldOrNull is { } world ? Above(world, hit) : hit);
    }

    private Entity Above(World world, Entity hit)
    {
        for (var entity = hit; EntityList.ParentOf(world, entity) is { IsNull: false } parent; entity = parent)
        {
            if (entity == Selected)
                return parent;
        }

        return hit;
    }

    private void DrawSelection()
    {
        var gizmos = _tree.Root.OverlayGizmos;
        gizmos.Clear(); // of a frame that was not drawn
        if (_tree.WorldOrNull is not { } world || !EntityBox.TryGet(world, Selected, _tree.Root.World3D.OriginCell, out var place, out var box))
            return;
        gizmos.SetCamera(Camera.View.Position, Camera.View.Forward, Camera.View.Up, orthographic: false);
        EntityBox.Draw(gizmos, place, box, Camera.View, BoxColor, 2f * _tree.Root.PointScale);
    }

    public void Dispose()
    {
        Close();
        _panels?.Remove();
        _panels = null;
    }
}
