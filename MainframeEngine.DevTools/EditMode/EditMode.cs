using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;
using Silk.NET.Input;

namespace MainframeEngine.DevTools;

/// <summary>
/// Edit mode (docs/tools/edit-mode.md, ADR 0317): a developer flies around a running game and selects what is in it. The game gets no input meanwhile. Whether
/// its time goes on is another switch: opening holds it (<see cref="SceneTree.Hold"/>), and it can be played and stepped from here.
/// </summary>
[SuppressMessage("Performance", "CA1812", Justification = "The engine makes it, by name.")]
internal sealed class EditMode : IEngineTool
{
    /// <summary>Under the dev overlay and Studio, over everything of the game.</summary>
    public const int LayerOrder = DevOverlay.LayerOrder - 2 * ToolShell.Layers;

    // A second click this near to the first, in window points, means the same thing.
    private const float SameSpot = 3f;

    private static readonly Vector4 BoxColor = new(1f, 0.62f, 0.11f, 1f);

    private readonly SceneTree _tree;
    private readonly bool[] _keys = new bool[(int)Key.Menu + 1];
    private EditPanels? _panels;
    private bool _closeRequested;
    private bool _studioRequested;

    // What the game had, to give back.
    private bool _wasHeld;
    private float _timeScale;
    private ICamera? _cameraOverride;

    private Vector2 _mouse;
    private PickHandle _pick;
    private Vector2 _pickedAt;
    private Vector2 _lastPickedAt = new(float.NaN);
    private Entity _lastHit;
    private EntityCopy? _copy;
    private int _pastes; // of the same copy
    private bool _isQuitting;
    private bool _wasAsked; // the list has been on the screen
    private bool _mayQuit;

    public EditMode(SceneTree tree)
    {
        _tree = tree;
        Entities = new EntityList(tree);
        Inspector = new Inspector(tree) { Follow = Select };
        Review = new ChangeReview(tree, Inspector.History) { Written = Inspector.Recipes.Keep };
    }

    public bool IsOpen { get; private set; }

    public bool IsBusy => Inspector.Recipes.IsBusy;

    public EditCamera Camera { get; } = new();

    public EntityList Entities { get; }

    /// <summary>The components of the selected entity.</summary>
    public Inspector Inspector { get; }

    /// <summary>What is changed and in no file yet.</summary>
    public ChangeReview Review { get; }

    /// <summary>What moves, turns and scales the selected entity.</summary>
    public TransformHandles Handles { get; } = new();

    /// <summary>The signs of lights, cameras and sounds.</summary>
    public EntityIcons Icons { get; } = new();

    /// <summary>Handles go in steps; Ctrl turns that around for as long as it is down.</summary>
    public bool Snaps { get; set; }

    /// <summary>The entity that is selected, or <see cref="Entity.Null"/>.</summary>
    public Entity Selected => Entities.Selected;

    /// <summary>The game's time goes on.</summary>
    public bool IsPlaying => !_tree.IsHeld;

    /// <summary>The right mouse button is down: the mouse looks around and the keys fly.</summary>
    public bool IsLooking { get; private set; }

    /// <summary>Its document; null until it was opened once.</summary>
    internal UiView? View => _panels?.View;

    internal ToolTips? Tips => _panels?.Tips;

    public void Open()
    {
        if (IsOpen)
            return;
        _tree.OpenTool?.Close();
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
        _isQuitting = false; // back to the game
        EndDrag();
        LetGo();
        _pick = default;
        _tree.WindowFocusChanged -= OnFocusChanged;
        _tree.Input.MouseModeOverride = null;
        _tree.Root.CameraOverride = _cameraOverride;
        _tree.TimeScale = _timeScale;
        Review.IsOpen = false;
        Review.Update();
        _panels?.Update(0f); // a last time: how much is not kept is still to be seen in the game
        _panels?.Screen.Visible = Review.Rows.Count > 0;
        _tree.Servers.Get<UiServer>()?.ToolLayer = null;
        if (_wasHeld)
            _tree.Hold();
        else
            _tree.Release();
    }

    /// <summary>Closes it at the next update: for the buttons in its own document.</summary>
    public void RequestClose() => _closeRequested = true;

    /// <summary>Opens Studio in place of it at the next update.</summary>
    public void RequestStudio() => (_closeRequested, _studioRequested) = (true, true);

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
    public void Select(Entity entity)
    {
        EndDrag();
        Entities.Select(entity);
    }

    /// <summary>Moves the camera so that the selected entity fills the view.</summary>
    public void FrameSelection()
    {
        if (_tree.WorldOrNull is { } world && EntityBox.TryGet(world, Selected, _tree.Root.World3D.OriginCell, out var place, out var box))
            Camera.Frame(box.IsEmpty ? new Aabb(place.Translation - new Vector3(0.5f), place.Translation + new Vector3(0.5f)) : box.Transform(place));
    }

    public void Update(double delta)
    {
        var seconds = (float)delta;
        Inspector.UpdateRecipes();
        if (!IsOpen)
            return;
        if (_closeRequested)
        {
            Close();
            if (_studioRequested)
                (_tree.Studio ??= StudioLink.Create(_tree))?.Open();
            _studioRequested = false;
            return;
        }

        if (_tree.WorldOrNull is { } edited && EntitySwitch.IsHidden(edited, Selected))
            Select(Entity.Null); // undone or redone away
        _wasAsked = _isQuitting;
        _tree.Frames.Request(); // a game that draws on demand draws every frame meanwhile
        TakePick();
        if (IsLooking)
            Camera.Fly(FlyDirection(), IsDown(Key.ShiftLeft, Key.ShiftRight), seconds);
        Entities.Update(seconds);
        UpdateHandles();
        Inspector.Update(Selected, seconds);
        Review.Update();
        _panels?.Update(seconds);
        DrawSelection();
    }

    public void HandleInput(InputEvent inputEvent)
    {
        _panels?.HandleInput(inputEvent);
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

        if (Handles.IsDragging && inputEvent is InputEventMouseMotion held)
        {
            _mouse = held.Position; // the entity follows at the next update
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
                {
                    Inspector.Release();
                    UpdateHandles(); // to where the mouse was let go
                    EndDrag();
                }

                break;
            case InputEventMouseButton { Pressed: true } button when !taken:
                _mouse = button.Position;
                _panels?.Blur();
                Inspector.EndTyping();
                if (button.Button == MouseButton.Right)
                    StartLooking();
                else if (button.Button == MouseButton.Left && !TakeHandle())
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
            case Key.W when !command:
                SetMode(HandleMode.Move);
                break;
            case Key.E when !command: // with Ctrl and Shift it closes edit mode
                SetMode(HandleMode.Turn);
                break;
            case Key.R when !command:
                SetMode(HandleMode.Scale);
                break;
            case Key.X when !command:
                ToggleOwnAxes();
                break;
            case Key.C when command:
                Copy();
                break;
            case Key.V when command:
                Paste();
                break;
            case Key.D when command:
                Copy();
                Paste();
                break;
            case Key.Delete or Key.Backspace:
                Delete();
                break;
            case Key.Space:
                TogglePlay();
                break;
            case Key.Period:
                Step();
                break;
            case Key.F when !command:
                FrameSelection();
                break;
            case Key.Escape when Handles.IsDragging:
                CancelDrag();
                break;
            case Key.Escape when Review.IsOpen && !_isQuitting:
                ToggleReview();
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
        if (Icons.At(point) is { IsNull: false } sign)
        {
            SelectHit(sign, point);
            return;
        }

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

    // ── Keep or revert ─────────────────────────────────────────────────────────

    /// <summary>Shows what was changed, or hides it.</summary>
    public void ToggleReview()
    {
        EndDrag();
        Inspector.EndTyping();
        Review.Update();
        Review.IsOpen = !Review.IsOpen;
        if (!Review.IsOpen && _isQuitting)
            Quit(); // the list of what was not kept is written then
    }

    public void KeepSelected() => Finish(Review.Finish);

    public void KeepAll() => Finish(Review.KeepAll);

    public void RevertAll() => Finish(Review.RevertAll);

    private void Finish(Func<IReadOnlyDictionary<Entity, string>> finish)
    {
        EndDrag();
        Inspector.EndTyping();
        var selected = Selected;
        var names = finish();
        if (Review.Rows.Count > 0)
            return; // it did not work, and says why
        Review.IsOpen = false;
        Inspector.Invalidate();
        Entities.Invalidate();
        if (names.TryGetValue(selected, out var name) && _tree.CurrentSceneEntities is { } level)
            Select(level.Find(name)); // the one that is in the file now
        if (_isQuitting)
            Quit();
    }

    private void Quit()
    {
        _isQuitting = false;
        _mayQuit = true;
        _tree.Quit();
    }

    /// <summary>The game is about to end. False for not yet: there are changes to look at first. Whoever closes it again means it.</summary>
    public bool MayQuit()
    {
        EndDrag();
        Inspector.EndTyping();
        Review.Update();
        if (_isQuitting)
            return _wasAsked; // SDL tells of one click on the button of the window twice
        if (_mayQuit || Review.Rows.Count == 0)
            return true;
        Open();
        (_isQuitting, _wasAsked, Review.IsOpen) = (true, false, true);
        return false;
    }

    /// <summary>The list is shown because the game was closed.</summary>
    public bool IsQuitting => _isQuitting;

    // ── Copy, paste, delete ────────────────────────────────────────────────────

    /// <summary>Remembers the selected entity as it is now, with what is attached to it.</summary>
    public void Copy()
    {
        if (_tree.WorldOrNull is { } world && !Selected.IsNull && world.IsAlive(Selected))
            (_copy, _pastes) = (new EntityCopy(world, Selected, exact: false), 0);
    }

    /// <summary>Puts what was copied beside where it was, attached to the same entity, and selects it.</summary>
    public void Paste()
    {
        if (_copy is not { } copy || _tree.WorldOrNull is not { } world)
            return;
        EndDrag();
        var made = copy.Paste(world);
        var names = EntityList.GivenNames(world);
        foreach (var (source, entity) in copy.Sources.Zip(made))
        {
            EntitySceneReader.AddGlobalTransform(world, entity);
            names[entity] = entity == made[0] ? NewName(world, source) : NamePart(EntityList.NameOf(world, copy.Sources.First()), EntityList.NameOf(world, source)) is { } part ? $"{names[made[0]]}/{part}" : NewName(world, source);
        }

        if (!world.Has<Parent>(made[0]))
            world.Add<WithScene>(made[0]); // it goes when the scene does, as the original

        _pastes++;
        var origin = _tree.Root.World3D.OriginCell;
        if (world.Has<LocalTransform>(made[0]) && EntityBox.TryGet(world, made[0], origin, out _, out var box))
            world.Get<LocalTransform>(made[0]).Translation.X += _pastes * (box.IsEmpty ? 1f : MathF.Max(box.Extents.X * 2.2f, 0.1f) * world.Read<LocalTransform>(made[0]).Scale.X);
        Inspector.History.Add(new EntityChange(new EntitySwitch(world, made[0]), new EntityCopy(world, made[0], exact: false),
            made.Zip(copy.Sources).ToDictionary(static pair => pair.First, pair => copy.Places[pair.Second]))
        { Level = _tree.CurrentSceneEntities?.Scene is { Model: null } ? _tree.CurrentSceneEntities.Path : null });
        Select(made[0]);
    }

    /// <summary>Takes the selected entity out of the game, with what is attached to it.</summary>
    public void Delete()
    {
        if (_tree.WorldOrNull is not { } world || Selected.IsNull || !world.IsAlive(Selected))
            return;
        EndDrag();
        var entity = new EntitySwitch(world, Selected);
        if (entity.Hide())
            Inspector.History.Add(new EntityChange(entity));
        Select(Entity.Null);
        Entities.Invalidate();
    }

    // What is in a model or a scene within the scene is called "lamp/bulb".
    private static string? NamePart(string root, string name) => name.StartsWith(root + "/", StringComparison.Ordinal) ? name[(root.Length + 1)..] : null;

    // "crate 2" after "crate" and "crate 1"; what has only a number is called after what it is.
    private string NewName(World world, Entity source)
    {
        if (!EntityList.GivenNames(world).TryGetValue(source, out var name) && (name = WorldInspector.NameOf(world, source)).Length == 0)
            name = world.IsAlive(source) ? Entities.KindOf(world, source) : "";
        var taken = new HashSet<string>(EntityList.GivenNames(world).Values, StringComparer.Ordinal);
        var scene = world.HasResource<SceneEntities>() ? world.Resource<SceneEntities>() : SceneEntities.None;
        var stem = name.Split('/')[^1].TrimEnd("0123456789".ToCharArray()).TrimEnd();
        for (var i = 2; ; i++)
        {
            var next = $"{(stem.Length == 0 ? "entity" : stem)} {i}";
            if (!taken.Contains(next) && scene.Find(next).IsNull)
                return next;
        }
    }

    // ── Handles ────────────────────────────────────────────────────────────────

    /// <summary>What the handles do from now on. A drag goes on as it began.</summary>
    public void SetMode(HandleMode mode)
    {
        if (!Handles.IsDragging)
            Handles.Mode = mode;
    }

    public void ToggleOwnAxes()
    {
        if (!Handles.IsDragging)
            Handles.IsOwn = !Handles.IsOwn;
    }

    private HandleView ViewNow() => new(Camera.View, Vector2.Max(_tree.Root.Size / Math.Max(_tree.Root.PointScale, 0.01f), Vector2.One));

    private bool TakeHandle() =>
        _tree.WorldOrNull is { } world && EntityBox.TryGet(world, Selected, _tree.Root.World3D.OriginCell, out var place, out _) && Handles.Begin(ViewNow(), world, Selected, place, _mouse);

    private void UpdateHandles()
    {
        if (Handles.IsDragging)
            Handles.Drag(ViewNow(), _mouse, Snaps != IsDown(Key.ControlLeft, Key.ControlRight));
        else if (!IsLooking && _panels?.IsUnderMouse != true && _tree.WorldOrNull is { } world && EntityBox.TryGet(world, Selected, _tree.Root.World3D.OriginCell, out var place, out _))
            Handles.Hover(ViewNow(), world, Selected, place, _mouse);
        else
            Handles.Forget();
    }

    // One change to undo, however far it went.
    private void EndDrag()
    {
        if (Handles.End() is { } change)
            Inspector.RememberTransform(Selected, change.Field, change.Before);
    }

    private void CancelDrag()
    {
        if (Handles.End() is not { } change)
            return;
        Inspector.RememberTransform(Selected, change.Field, change.Before);
        Inspector.Undo();
    }

    private void DrawSelection()
    {
        var gizmos = _tree.Root.OverlayGizmos;
        gizmos.Clear(); // of a frame that was not drawn
        if (_tree.WorldOrNull is not { } world)
            return;
        var (view, scale) = (ViewNow(), _tree.Root.PointScale);
        gizmos.SetCamera(Camera.View.Position, Camera.View.Forward, Camera.View.Up, orthographic: false);
        Icons.Draw(gizmos, view, world, _tree.Root.World3D.OriginCell, scale);
        if (!EntityBox.TryGet(world, Selected, _tree.Root.World3D.OriginCell, out var place, out var box))
            return;
        if (!EntityIcons.DrawShape(gizmos, world, Selected, place, view.Size.X / view.Size.Y, 1.5f * scale) || !box.IsEmpty)
            EntityBox.Draw(gizmos, place, box, Camera.View, BoxColor, 2f * scale);
        if (TransformHandles.CanChange(world, Selected))
            Handles.Draw(gizmos, view, place, scale);
    }

    public void Dispose()
    {
        Close();
        Inspector.Recipes.Dispose();
        Review.Rescue();
        _panels?.Remove();
        _panels = null;
    }
}
