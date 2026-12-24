using System.Globalization;
using System.Numerics;
using MainframeEngine.Ecs;
using MainframeEngine.UI.Rml;

namespace MainframeEngine.DevTools;

/// <summary>The document of edit mode: the bar at the top and the list of entities. It is in the assembly, so a Release build has no file of it.</summary>
internal sealed class EditPanels : UiOverlay
{
    // As in edit.rcss.
    private const float RowHeight = 22f;

    private const int RowsPerNotch = 3;

    private static readonly RmlStructType<EntityRow> s_row = new RmlStructType<EntityRow>()
        .Member("name", static r => r.Name)
        .Member("kind", static r => r.Kind)
        .Member("indent", static r => r.Depth * 14)
        .Member("arrow", static r => !r.HasChildren ? 0 : r.IsExpanded ? 2 : 1)
        .Member("selected", static r => r.IsSelected);

    private static readonly RmlStructType<Shown> s_field = new RmlStructType<Shown>()
        .Member("label", static f => f.Row.Label)
        .Member("indent", static f => f.Row.Depth * 10)
        .Member("arrow", static f => !f.Row.CanOpen ? 0 : f.Row.IsOpen ? 2 : 1)
        .Member("head", static f => f.Row.Kind == RowKind.Head)
        .Member("option", static f => f.Row.Kind == RowKind.Option)
        .Member("toggle", static f => f.Row.Kind == RowKind.Toggle)
        .Member("on", static f => f.Row.IsOn)
        .Member("swatch", static f => f.Row.Swatch)
        .Member("action", static f => f.Row.Action)
        .Member("typed", static f => f.Row.CellCount > 0)
        .Member("cells", static f => f.Row.CellCount)
        .Member("value", static f => f.Row.CellCount > 0 ? "" : f.Row.Cells[0])
        .Member("c0", static f => f.Text(0))
        .Member("c1", static f => f.Text(1))
        .Member("c2", static f => f.Text(2))
        .Member("c3", static f => f.Text(3))
        .Member("typing", static f => f.Row.Typing)
        .Member("marked", static f => f.Row.Typing >= 0 && f.Inspector.IsMarked(f.Row, f.Row.Typing));

    private static readonly RmlStructType<PendingChange> s_change = new RmlStructType<PendingChange>()
        .Member("owner", static c => c.Owner)
        .Member("what", static c => c.What)
        .Member("values", static c => c.Values)
        .Member("moved", static c => c.HasMovedOn)
        .Member("kept", static c => c.IsKept);

    // More would take the document long to lay out; the buttons are for all of them.
    private const int MostChanges = 200;

    private readonly EditMode _mode;
    private readonly List<PendingChange> _changes = [];
    private int _reviewed = -1;
    private readonly List<Shown> _fields = [];
    private int _inspected = -1;
    private readonly SceneTree _tree;
    private RmlDataModel? _model;
    private State _shown;
    private int _rows = -1;

    private readonly record struct Shown(Inspector Inspector, InspectorRow Row)
    {
        public string Text(int cell) => cell < Row.CellCount ? Inspector.Shown(Row, cell) : "";
    }

    // Compared each frame, so that text is only made when something else is to be read.
    private readonly record struct State(bool Playing, float TimeScale, float Speed, Entity Selected, Vector3 Position, int Count, int Left, int First, int Capacity, HandleMode Mode, bool Own, bool Snaps, bool Icons,
        bool Open, bool Reviewing, int Changes);

    public EditPanels(EditMode mode, SceneTree tree)
        : base("EditMode", "", EditMode.LayerOrder)
    {
        (_mode, _tree) = (mode, tree);
        Screen.IgnoreUserScale = true; // a developer tool: the player's UI scale is not for it
        View.AutoFocus = false;
        View.Rml = Read("edit.rml").Replace("/*edit.rcss*/", Read("edit.rcss"), StringComparison.Ordinal);
        Present(tree);
    }

    private static string Read(string file)
    {
        using var stream = typeof(EditPanels).Assembly.GetManifestResourceStream(file) ?? throw new InvalidOperationException($"{file} is not in the assembly.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private protected override void OnOpened(SceneTree tree)
    {
        var list = _mode.Entities;
        _model = CreateModel("edit")?
            .Bind("playing", this, static p => p._shown.Playing)
            .Bind("scale", this, static p => p._shown.TimeScale)
            .Bind("speed", this, static p => p._shown.Speed)
            .Bind("selection", this, static p => p.DescribeSelection())
            .Bind("count", this, static p => p._shown.Count)
            .Bind("left", this, static p => p._shown.Left)
            .Bind("scrolls", this, static p => p._shown.Count > p._shown.Capacity)
            .Bind("thumbTop", this, static p => Percent(p._shown.First, p._shown.Count))
            .Bind("thumbHeight", this, static p => Percent(p._shown.Capacity, p._shown.Count))
            .Bind("filter", list, static l => l.Filter, static (l, value) => l.Filter = value)
            .BindList("rows", list.Shown, s_row)
            .BindList("fields", _fields, s_field)
            .Bind("problem", _mode.Inspector, static i => i.Problem)
            .Bind("inspects", this, static p => !p._shown.Selected.IsNull)
            .Event("press", e => _mode.Inspector.Press(Row(e), (int)e.GetArgument(1).GetDouble(), (float)e.Event.GetParameter("mouse_x", 0.0) / Math.Max(_tree.Root.PointScale, 0.01f)))
            .Event("choose", e => _mode.Inspector.Click(Row(e)))
            .Event("open", e => _mode.Inspector.Open(Row(e)))
            .Event("act", e => _mode.Inspector.Act(Row(e)))
            .Event("add", _mode.Inspector.ToggleAdding)
            .Event("undo", _mode.Inspector.Undo)
            .Event("redo", _mode.Inspector.Redo)
            .Bind("mode", this, static p => (int)p._shown.Mode)
            .Bind("own", this, static p => p._shown.Own)
            .Bind("snaps", this, static p => p._shown.Snaps)
            .Bind("icons", this, static p => p._shown.Icons)
            .Event("mode", e => _mode.SetMode((HandleMode)Row(e)))
            .Event("axes", _mode.ToggleOwnAxes)
            .Event("snap", () => _mode.Snaps = !_mode.Snaps)
            .Event("signs", () => _mode.Icons.Visible = !_mode.Icons.Visible)
            .Bind("open", this, static p => p._shown.Open)
            .Bind("reviewing", this, static p => p._shown.Reviewing)
            .Bind("unsaved", this, static p => p._shown.Changes)
            .Bind("unlisted", this, static p => Math.Max(p._shown.Changes - MostChanges, 0))
            .Bind("quitting", _mode, static m => m.IsQuitting)
            .Bind("message", _mode.Review, static r => r.Message)
            .BindList("changes", _changes, s_change)
            .Event("review", _mode.ToggleReview)
            .Event("pick", e => _mode.Review.Toggle(Row(e)))
            .Event("keep", _mode.KeepSelected)
            .Event("keepall", _mode.KeepAll)
            .Event("revertall", _mode.RevertAll)
            .Event("play", _mode.TogglePlay)
            .Event("step", _mode.Step)
            .Event("slower", () => ChangeTimeScale(0.5f))
            .Event("faster", () => ChangeTimeScale(2f))
            .Event("frame", _mode.FrameSelection)
            .Event("leave", _mode.RequestClose)
            .Event("select", e => list.SelectRow(Row(e)))
            .Event("toggle", e => list.ToggleRow(Row(e)))
            .Event("wheel", e => list.First += (int)(e.Event.GetParameter("wheel_delta_y", 0.0) * RowsPerNotch))
            .Event("scrub", e => Scrub((float)e.Event.GetParameter("mouse_y", 0.0)));
    }

    private static int Row(RmlDataEvent e) => e.ArgumentCount > 0 ? (int)e.GetArgument(0).GetDouble() : -1;

    private static float Percent(int part, int whole) => whole <= 0 ? 0f : Math.Clamp(100f * part / whole, 0f, 100f);

    private void ChangeTimeScale(float factor) => _mode.SetTimeScale(Math.Clamp(_tree.TimeScale * factor, 1f / 16f, 4f));

    // The row that the mouse is at on the bar goes to the middle.
    private void Scrub(float y)
    {
        var bar = View.FindLive("bar");
        if (!bar.IsNull && bar.Bounds is { Height: > 0f } bounds)
            _mode.Entities.First = (int)((y - bounds.Y) / bounds.Height * _mode.Entities.Count) - (_mode.Entities.Capacity / 2);
    }

    /// <summary>The mouse is over the bar or the list.</summary>
    public bool IsUnderMouse => Screen.Context is { IsDisposed: false, IsMouseInteracting: true };

    /// <summary>Takes the focus from a text field.</summary>
    public void Blur()
    {
        if (Screen.Context is { IsDisposed: false } context && UiServer.HasElementFocus(context.FocusElement))
            context.FocusElement.Blur();
    }

    /// <summary>Takes it from a button or a row that was clicked, so that Space plays the game and does not press the button again. A text field keeps it.</summary>
    public void BlurButton()
    {
        if (Screen.Context is { IsDisposed: false } context && context.FocusElement is { IsNull: false } focus && focus.TagName != "input")
            Blur();
    }

    /// <summary>Before the frame that is drawn: says what is new.</summary>
    public void Update()
    {
        var list = _mode.Entities;
        var rows = View.FindLive("rows");
        if (!rows.IsNull && Screen.Context is { } context && rows.Bounds is { Height: > 0f } bounds)
            list.Capacity = (int)(bounds.Height / (RowHeight * context.DensityIndependentPixelRatio));
        if (_model is null)
            return;
        if (_rows != list.Version)
        {
            _rows = list.Version;
            _model.Dirty("rows");
        }

        if (_inspected != _mode.Inspector.Version)
        {
            _inspected = _mode.Inspector.Version;
            _fields.Clear();
            foreach (var row in _mode.Inspector.Rows)
                _fields.Add(new Shown(_mode.Inspector, row));
            _model.Dirty("fields");
            _model.Dirty("problem");
        }

        if (_reviewed != _mode.Review.Version)
        {
            _reviewed = _mode.Review.Version;
            _changes.Clear();
            _changes.AddRange(_mode.Review.Rows.Take(MostChanges));
            _model.Dirty("changes");
            _model.Dirty("message");
        }

        var state = new State(_mode.IsPlaying, _tree.TimeScale, _mode.Camera.Speed, list.Selected, PositionOf(list.Selected), list.Count, list.Left, list.First, list.Capacity,
            _mode.Handles.Mode, _mode.Handles.IsOwn, _mode.Snaps, _mode.Icons.Visible,
            _mode.IsOpen, _mode.Review.IsOpen, _mode.Review.Rows.Count);
        if (state == _shown)
            return;
        _shown = state;
        _model.Dirty("open");
        _model.Dirty("reviewing");
        _model.Dirty("unsaved");
        _model.Dirty("unlisted");
        _model.Dirty("quitting");
        _model.Dirty("playing");
        _model.Dirty("scale");
        _model.Dirty("speed");
        _model.Dirty("selection");
        _model.Dirty("inspects");
        _model.Dirty("mode");
        _model.Dirty("own");
        _model.Dirty("snaps");
        _model.Dirty("icons");
        _model.Dirty("count");
        _model.Dirty("left");
        _model.Dirty("scrolls");
        _model.Dirty("thumbTop");
        _model.Dirty("thumbHeight");
    }

    // In whole centimetres, which is what is shown.
    private Vector3 PositionOf(Entity entity) =>
        !entity.IsNull && _tree.WorldOrNull is { } world && EntityPlace.TryModel(world, entity, _tree.Root.World3D.OriginCell, out var place)
            ? Vector3.Round(place.Translation * 100f) / 100f
            : new Vector3(float.NegativeInfinity);

    private string DescribeSelection()
    {
        if (_shown.Selected.IsNull || _tree.WorldOrNull is not { } world || !world.IsAlive(_shown.Selected))
            return "";
        var name = EntityList.NameOf(world, _shown.Selected);
        if (_mode.Entities.KindOf(world, _shown.Selected) is { Length: > 0 } kind)
            name += $" · {kind}";
        var at = _shown.Position;
        return float.IsFinite(at.X) ? string.Create(CultureInfo.InvariantCulture, $"{name} · {at.X:0.##}, {at.Y:0.##}, {at.Z:0.##}") : name;
    }

    /// <summary>Ends it at once; nothing of its own closes it.</summary>
    public void Remove()
    {
        Tree?.RemoveOverlay(this);
        Abandon();
    }
}
