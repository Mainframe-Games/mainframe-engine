using System.Globalization;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

internal enum RowKind
{
    /// <summary>Text to read.</summary>
    Info,

    /// <summary>The name of a component.</summary>
    Head,

    /// <summary>One to four numbers, to type or to drag.</summary>
    Numbers,

    /// <summary>Text to type.</summary>
    Text,

    /// <summary>On or off, by a click.</summary>
    Toggle,

    /// <summary>One of an enum's names; opens to show them all.</summary>
    Choice,

    /// <summary>One of those names, or a component that can be added.</summary>
    Option,

    /// <summary>Another entity, which a click selects.</summary>
    Link,

    /// <summary>What to look for among the components that can be added.</summary>
    Search,
}

/// <summary>A line of the inspector.</summary>
internal sealed class InspectorRow
{
    public required RowKind Kind { get; init; }

    public required string Label { get; init; }

    public int Depth { get; init; }

    public Slot? Slot { get; init; }

    /// <summary>Which rows stay open when the list is made again: the names on the way here.</summary>
    public required string Path { get; init; }

    public bool CanOpen { get; init; }

    public bool IsOpen { get; init; }

    /// <summary>What the button at the end does; empty for no button.</summary>
    public string Action { get; init; } = "";

    /// <summary>For <see cref="RowKind.Option"/>: what a click chooses. For a head: its component.</summary>
    public object? Choice { get; init; }

    /// <summary>Its numbers, or in the first its text.</summary>
    public string[] Cells { get; } = ["", "", "", ""];

    public int CellCount { get; init; }

    /// <summary>For a colour, as RCSS has it; else empty.</summary>
    public string Swatch { get; set; } = "";

    public bool IsOn { get; set; }

    /// <summary>The cell that is typed in, or -1.</summary>
    public int Typing { get; set; } = -1;
}

/// <summary>
/// The components of the selected entity as rows, and what a click, a drag or a key on one changes. The document (<see cref="EditPanels"/>) only shows it.
/// Looking for changes compares the bytes of the components, so an entity that stays the same costs no allocation.
/// </summary>
internal sealed class Inspector(SceneTree tree)
{
    private const string RecipePath = "recipe";

    private const float SecondsBetweenLooks = 0.1f;

    // In points: less is a click, which types.
    private const float DragBegins = 3f;

    private readonly HashSet<string> _toggled = new(StringComparer.Ordinal); // open, or closed for a component
    private readonly Dictionary<int, byte[]> _seen = [];
    private readonly Dictionary<string, ColorSlot.Picked> _picked = new(StringComparer.Ordinal);
    private World? _world;
    private Entity _entity;
    private Archetype? _archetype;
    private float _sinceLook;
    private bool _dirty;
    private bool _adding;

    // The number that the mouse is on.
    private InspectorRow? _pressed;
    private int _pressedCell;
    private float _pressedAt;
    private bool _dragging;
    private object? _dragStart;
    private object? _wholeStart; // of what is noted for undo

    // What is typed.
    private InspectorRow? _typed;
    private string _text = "";
    private bool _replaces; // the next letter does, as if all of it were selected

    public List<InspectorRow> Rows { get; } = [];

    public EditHistory History { get; } = new();

    /// <summary>Goes up when <see cref="Rows"/> have changed.</summary>
    public int Version { get; private set; }

    /// <summary>Why the last change was not taken; empty when it was.</summary>
    public string Problem { get; private set; } = "";

    /// <summary>Keys are letters, not shortcuts.</summary>
    public bool IsTyping => _typed is not null;

    /// <summary>A number is dragged, or may be from here.</summary>
    public bool HasMouse => _pressed is not null;

    /// <summary>What a click on a row that names an entity selects.</summary>
    public Action<Entity>? Follow { get; set; }

    /// <summary>The recipes of terrains.</summary>
    public RecipePreview Recipes { get; } = new(tree);

    public void Update(Entity entity, float delta)
    {
        var world = tree.WorldOrNull;
        if (entity != _entity || !ReferenceEquals(world, _world))
        {
            StopTyping(keep: false);
            _pressed = null;
            (_entity, _world, _adding, Problem) = (entity, world, false, "");
            _picked.Clear();
            _dirty = true;
        }

        _sinceLook += delta;
        if (!_dirty && _sinceLook < SecondsBetweenLooks)
            return;
        _sinceLook = 0f;
        var alive = world is not null && !entity.IsNull && world.IsAlive(entity);
        var archetype = alive ? world!.Locate(entity, out _).Archetype : null;
        if (_dirty || !ReferenceEquals(archetype, _archetype))
        {
            (_dirty, _archetype) = (false, archetype);
            Build();
        }
        else if (archetype is not null && HasChanged(world!, archetype))
        {
            ReadValues();
        }
    }

    // ── Changing ───────────────────────────────────────────────────────────────

    /// <summary>The mouse went down on a cell.</summary>
    public void Press(int row, int cell, float x)
    {
        StopTyping(keep: true);
        if ((uint)row >= (uint)Rows.Count || Rows[row].Slot is not { } slot || (uint)cell >= (uint)Math.Max(1, Rows[row].CellCount))
            return;
        if (Rows[row].Kind is RowKind.Numbers or RowKind.Text)
            (_pressed, _pressedCell, _pressedAt, _dragging, _dragStart, _wholeStart) = (Rows[row], cell, x, false, slot.Exists ? slot.Get() : null, slot.Exists ? slot.Whole.Get() : null);
    }

    /// <summary>The mouse moved to <paramref name="x"/>, in points, with the button down.</summary>
    /// <param name="x">Where it is.</param>
    /// <param name="speed">How much a point counts for: 1, less for fine and more for coarse.</param>
    public void Drag(float x, float speed)
    {
        if (_pressed is not { Kind: RowKind.Numbers, Slot: { Exists: true } slot } || _dragStart is null)
            return;
        if (!_dragging && MathF.Abs(x - _pressedAt) < DragBegins)
            return;
        _dragging = true;
        var start = Numbers.Get(_dragStart, _pressedCell);
        var number = start + ((x - _pressedAt) * StepOf(slot, start) * speed);
        if (!Numbers.AreWhole(slot.Type))
            number = Math.Round(number, 3);
        Try(slot, Numbers.With(_dragStart, _pressedCell, Within(slot, number)));
    }

    /// <summary>The mouse button went up: ends a drag, which is one change to undo, or begins typing.</summary>
    public void Release()
    {
        if (_pressed is not { } row)
            return;
        _pressed = null;
        if (_dragging)
            Remember(row.Slot!.Whole, _wholeStart);
        else
            StartTyping(row, _pressedCell);
        _dragging = false;
    }

    /// <summary>A click on the value of a row that is no number or text.</summary>
    public void Click(int index)
    {
        StopTyping(keep: true);
        if ((uint)index >= (uint)Rows.Count)
            return;
        var row = Rows[index];
        switch (row.Kind)
        {
            case RowKind.Toggle:
                Change(row.Slot!, !(bool)row.Slot!.Get()!);
                break;
            case RowKind.Option when row.Choice is ComponentSchema schema:
                Add(schema);
                break;
            case RowKind.Option:
                Choose(row);
                break;
            case RowKind.Link when row.Slot?.Get() is Entity { IsNull: false } other:
                Follow?.Invoke(other);
                break;
            case RowKind.Head or RowKind.Choice or RowKind.Info:
                Open(index);
                break;
        }
    }

    /// <summary>Shows or hides what is in a row.</summary>
    public void Open(int index)
    {
        StopTyping(keep: true);
        if ((uint)index >= (uint)Rows.Count || !Rows[index].CanOpen)
            return;
        if (!_toggled.Remove(Rows[index].Path))
            _toggled.Add(Rows[index].Path);
        _dirty = true;
    }

    /// <summary>The button at the end of a row: takes a component away, or makes a material the entity's own.</summary>
    public void Act(int index)
    {
        StopTyping(keep: true);
        if ((uint)index >= (uint)Rows.Count || Rows[index].Action.Length == 0 || _world is not { } world || !world.IsAlive(_entity))
            return;
        var row = Rows[index];
        if (row.Choice is ComponentSchema schema && world.Has(_entity, schema.Component))
        {
            var had = new ComponentSwitch(world, _entity, schema);
            History.Add(new ComponentChange(had, schema.Box(world, _entity), null, FilePlace.Of(world, _entity)));
            had.Apply(null);
            _dirty = true;
        }
        else if (row.Slot is MaterialSlot && ((ResourceHandle<Material>)row.Slot.Get()!).Value is { } material)
        {
            Change(row.Slot, ResourceHandle.Of((Material)material.Duplicate()));
            _dirty = true;
        }
    }

    /// <summary>Shows the components that can be added, or hides them.</summary>
    public void ToggleAdding()
    {
        StopTyping(keep: false);
        _adding = !_adding && _archetype is not null;
        Build();
        if (_adding)
            StartTyping(Rows.Find(static row => row.Kind == RowKind.Search)!, 0);
    }

    /// <summary>Goes on with the terrains whose recipes were changed.</summary>
    public void UpdateRecipes()
    {
        if (!Recipes.Update(HashCode.Combine(Version, History.Version), _dragging))
            return;
        if (HasMouse || IsTyping)
            ReadValues();
        else
            _dirty = true; // the entity may have another terrain now
    }

    /// <summary>What it shows may be gone, or have changed.</summary>
    public void Invalidate() => _dirty = true;

    public void Undo() => Step(History.Undo);

    public void Redo() => Step(History.Redo);

    private void Step(Func<bool> step)
    {
        StopTyping(keep: true);
        Problem = "";
        step();
        _dirty = true;
    }

    private void Add(ComponentSchema schema)
    {
        if (_world is not { } world || !world.IsAlive(_entity) || world.Has(_entity, schema.Component))
            return;
        var added = new ComponentSwitch(world, _entity, schema);
        History.Add(new ComponentChange(added, null, added.New(), FilePlace.Of(world, _entity)));
        _toggled.Remove(schema.Name);
        _adding = false;
        _dirty = true;
    }

    private void Choose(InspectorRow option)
    {
        var slot = option.Slot!;
        if (slot.Type.IsDefined(typeof(FlagsAttribute), inherit: false))
        {
            var bits = BitsOf(slot.Get()!);
            var bit = BitsOf(option.Choice!);
            var all = bit != 0 && (bits & bit) == bit;
            Change(slot, Enum.ToObject(slot.Type, bit == 0 ? 0 : all ? bits & ~bit : bits | bit));
            return;
        }

        Change(slot, option.Choice);
        Open(Rows.FindIndex(row => row.Kind == RowKind.Choice && ReferenceEquals(row.Slot, slot)));
    }

    private void Change(Slot slot, object? value)
    {
        if (!slot.Exists)
            return;
        var before = slot.Whole.Get();
        if (Try(slot, value))
            Remember(slot.Whole, before);
    }

    /// <summary>Notes for undo that the handles changed a field of the <see cref="LocalTransform"/>, all of a drag at once.</summary>
    public void RememberTransform(Entity entity, string field, object before)
    {
        if (_world is { } world && ComponentSchemas.Find(typeof(LocalTransform)) is { } schema)
            Remember(FieldSlot.Of(new ComponentSlot(world, entity, schema)).First(slot => slot.Name == field), before);
    }

    private void Remember(Slot slot, object? before)
    {
        if (!slot.Exists || slot.Get() is var after && Equals(before, after))
            return;
        History.Add(new ValueChange(slot, before, after, ComponentField.Of(slot) is { } field ? FilePlace.Of(field.World, field.Entity) : null)
        {
            SeenOn = slot is PropertySlot && _world is { } world && world.IsAlive(_entity) ? FilePlace.Of(world, _entity).Path : null,
        });
    }

    // A setter may refuse a value.
    private bool Try(Slot slot, object? value)
    {
        Problem = "";
        try
        {
            slot.Set(value);
        }
        catch (Exception e) when (Unwrapped(e) is ArgumentException or InvalidOperationException or NotSupportedException or FormatException)
        {
            Problem = $"{slot.Name}: {Unwrapped(e).Message}";
        }

        ReadValues();
        return Problem.Length == 0;
    }

    private static Exception Unwrapped(Exception e) => e is System.Reflection.TargetInvocationException { InnerException: { } inner } ? inner : e;

    private static double Within(Slot slot, double number) => slot.Range is { } range ? Math.Clamp(number, range.Min, range.Max) : number;

    private static double StepOf(Slot slot, double start) => slot.Range is { } range ? (range.Max - range.Min) / 300.0
        : Numbers.AreWhole(slot.Type) ? Math.Max(0.2, Math.Abs(start) * 0.01)
        : slot.Type == typeof(System.Numerics.Quaternion) ? 0.5
        : Math.Clamp(Math.Abs(start) * 0.01, 0.01, 100.0);

    // ── Typing ─────────────────────────────────────────────────────────────────

    private void StartTyping(InspectorRow row, int cell)
    {
        (_typed, _text, _replaces) = (row, row.Cells[cell], true);
        row.Typing = cell;
        Version++;
    }

    public void Type(char letter)
    {
        if (_typed is null || char.IsControl(letter))
            return;
        SetText(_replaces ? letter.ToString() : _text + letter);
    }

    /// <summary>A key while <see cref="IsTyping"/>.</summary>
    public void TypeKey(Silk.NET.Input.Key key)
    {
        switch (key)
        {
            case Silk.NET.Input.Key.Backspace:
                SetText(_replaces || _text.Length == 0 ? "" : _text[..^1]);
                break;
            case Silk.NET.Input.Key.End or Silk.NET.Input.Key.Right:
                (_replaces, Version) = (false, Version + 1); // goes on after what is there
                break;
            case Silk.NET.Input.Key.Escape:
                _adding &= _typed?.Kind != RowKind.Search;
                StopTyping(keep: false);
                _dirty = true;
                break;
            case Silk.NET.Input.Key.Enter or Silk.NET.Input.Key.KeypadEnter:
                if (_typed?.Kind == RowKind.Search && Rows.Find(static row => row.Choice is ComponentSchema && row.Kind == RowKind.Option) is { Choice: ComponentSchema first })
                    Add(first);
                StopTyping(keep: true);
                break;
            case Silk.NET.Input.Key.Tab when _typed is { } row:
                var next = row.Typing + 1;
                StopTyping(keep: true);
                if (next < row.CellCount)
                    StartTyping(row, next);
                break;
        }
    }

    /// <summary>Takes what was typed, as a click elsewhere does.</summary>
    public void EndTyping() => StopTyping(keep: true);

    /// <summary>What a cell shows: the text with a mark at its end while it is typed in.</summary>
    public string Shown(InspectorRow row, int cell) => row.Typing != cell ? row.Cells[cell] : _replaces ? _text : _text + "|";

    /// <summary>The text of the cell is marked, and the next letter replaces it.</summary>
    public bool IsMarked(InspectorRow row, int cell) => _replaces && row.Typing == cell;

    private void SetText(string text)
    {
        (_text, _replaces) = (text, false);
        Version++;
        if (_typed?.Kind != RowKind.Search)
            return;
        Build(); // with what is looked for now
        _typed = Rows.Find(static row => row.Kind == RowKind.Search);
        _typed?.Typing = 0;
    }

    private void StopTyping(bool keep)
    {
        if (_typed is not { } row)
            return;
        _typed = null;
        var cell = row.Typing;
        row.Typing = -1;
        Version++;
        if (!keep || row.Kind == RowKind.Search || row.Slot is not { Exists: true } slot || _text == row.Cells[cell])
            return;
        if (row.Kind == RowKind.Numbers)
        {
            if (double.TryParse(_text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && double.IsFinite(number))
                Change(slot, Numbers.With(slot.Get()!, cell, Within(slot, number)));
            else
                Problem = $"'{_text}' is not a number.";
        }
        else
        {
            Change(slot, slot.Type == typeof(StringName) ? (object)(StringName)_text : _text);
        }
    }

    // ── The rows ───────────────────────────────────────────────────────────────

    private void Build()
    {
        if (_typed is { Kind: not RowKind.Search })
            StopTyping(keep: false);
        if (_pressed is not null && _dragging)
            Release();
        _pressed = null;
        Rows.Clear();
        _seen.Clear();
        if (_archetype is not null && _world is { } world)
        {
            if (_adding)
                BuildChoices(world);
            var schemas = SchemasOf(world);
            foreach (var schema in schemas)
                BuildComponent(world, schema);
            foreach (var component in WorldInspector.Describe(world, _entity))
            {
                if (!schemas.Exists(schema => schema.Type.Name == component.Name))
                    BuildReadOnly(component);
            }

            if (Recipes.Find(world, _entity) is { } land)
                BuildRecipe(land);
        }

        ReadValues();
    }

    // Where it is, then what it is.
    private static int RankOf(string component) => component switch { nameof(LocalTransform) or nameof(LocalTransform2D) => 0, nameof(MeshInstance) => 1, _ => 2 };

    // Those of the entity that files hold the value of, in the order they are shown in.
    private List<ComponentSchema> SchemasOf(World world)
    {
        var schemas = new List<ComponentSchema>();
        foreach (var id in world.Locate(_entity, out _).Archetype.Ids)
        {
            if (ComponentSchemas.Find(ComponentRegistry.Info(id).Type) is { } schema && !IsComputed(schema))
                schemas.Add(schema);
        }

        return [.. schemas.OrderBy(static schema => RankOf(schema.Name)).ThenBy(static schema => schema.Name, StringComparer.Ordinal)];
    }

    private static bool IsComputed(ComponentSchema schema) => Attribute.GetCustomAttribute(schema.Type, typeof(ComponentAttribute)) is ComponentAttribute { Computed: true };

    private void BuildComponent(World world, ComponentSchema schema)
    {
        var slot = new ComponentSlot(world, _entity, schema);
        var hasFields = !world.Bytes(_entity, schema.Component).IsEmpty;
        var open = hasFields && !_toggled.Contains(schema.Name); // closed only by hand
        Rows.Add(new InspectorRow
        {
            Kind = RowKind.Head,
            Label = schema.Name,
            Path = schema.Name,
            Slot = slot,
            CanOpen = hasFields,
            IsOpen = open,
            Action = "Remove",
            Choice = schema,
        });
        if (!open)
            return;
        foreach (var field in FieldSlot.Of(slot))
        {
            if (schema.Type == typeof(MeshInstance) && field.Name == nameof(MeshInstance.Material))
                Build(new MaterialSlot(world, _entity), 1, schema.Name);
            else
                Build(field, 1, schema.Name);
        }
    }

    private void BuildReadOnly(ComponentValueInfo component)
    {
        var path = component.Name;
        var open = _toggled.Contains(path);
        Rows.Add(new InspectorRow { Kind = RowKind.Head, Label = component.Name, Path = path, CanOpen = component.Fields.Length > 0, IsOpen = open });
        if (!open)
            return;
        foreach (var field in component.Fields)
        {
            var row = new InspectorRow { Kind = RowKind.Info, Label = field.Name, Depth = 1, Path = $"{path}.{field.Name}" };
            row.Cells[0] = field.Value;
            Rows.Add(row);
        }
    }

    // What the terrain was generated from. Its steps are open unless closed by hand.
    private void BuildRecipe(RecipePreview.Land land)
    {
        var open = !_toggled.Contains(RecipePath);
        Rows.Add(new InspectorRow { Kind = RowKind.Head, Label = $"Recipe {Path.GetFileName(land.Path)}", Path = RecipePath, CanOpen = true, IsOpen = open });
        if (!open)
            return;
        Rows.Add(new InspectorRow { Kind = RowKind.Info, Label = "Terrain", Depth = 1, Path = $"{RecipePath}:state" });
        foreach (var property in PropertySlot.Of(land.Recipe))
            Build(property, 1, RecipePath);
    }

    private void BuildChoices(World world)
    {
        Rows.Add(new InspectorRow { Kind = RowKind.Search, Label = "Add", Path = "+", CellCount = 1 });
        foreach (var schema in ComponentSchemas.All)
        {
            if (!world.Has(_entity, schema.Component) && schema.Name.Contains(_typed?.Kind == RowKind.Search && !_replaces ? _text : "", StringComparison.OrdinalIgnoreCase))
                Rows.Add(new InspectorRow { Kind = RowKind.Option, Label = schema.Name, Depth = 1, Path = $"+{schema.Name}", Choice = schema });
        }
    }

    private void Build(Slot slot, int depth, string above)
    {
        var path = $"{above}.{slot.Name}";
        var open = _toggled.Contains(path);
        var label = LabelOf(slot.Name);
        var numbers = Numbers.CountIn(slot.Type);
        var value = slot.Get();
        if (Colors.Is(slot))
        {
            Rows.Add(new InspectorRow { Kind = RowKind.Info, Label = label, Depth = depth, Path = path, Slot = slot, CanOpen = true, IsOpen = open });
            if (open)
                BuildColor(slot, depth + 1, path);
        }
        else if (numbers > 0)
        {
            Rows.Add(new InspectorRow { Kind = RowKind.Numbers, Label = label, Depth = depth, Path = path, Slot = slot, CellCount = numbers });
        }
        else if (slot.Type == typeof(bool))
        {
            Rows.Add(new InspectorRow { Kind = RowKind.Toggle, Label = label, Depth = depth, Path = path, Slot = slot });
        }
        else if (slot.Type == typeof(string) || slot.Type == typeof(StringName))
        {
            Rows.Add(new InspectorRow { Kind = RowKind.Text, Label = label, Depth = depth, Path = path, Slot = slot, CellCount = 1 });
        }
        else if (slot.Type == typeof(Entity))
        {
            Rows.Add(new InspectorRow { Kind = RowKind.Link, Label = label, Depth = depth, Path = path, Slot = slot });
        }
        else if (slot.Type.IsEnum)
        {
            Rows.Add(new InspectorRow { Kind = RowKind.Choice, Label = label, Depth = depth, Path = path, Slot = slot, CanOpen = true, IsOpen = open });
            if (!open)
                return;
            foreach (var choice in Enum.GetValuesAsUnderlyingType(slot.Type).Cast<object>().Select(it => Enum.ToObject(slot.Type, it)).Distinct())
                Rows.Add(new InspectorRow { Kind = RowKind.Option, Label = choice.ToString()!, Depth = depth + 1, Path = $"{path}.{choice}", Slot = slot, Choice = choice });
        }
        else if (value is IResourceHandle or Resource || typeof(Resource).IsAssignableFrom(slot.Type))
        {
            BuildResource(slot, value is IResourceHandle handle ? handle.Resource : value as Resource, label, depth, path, open);
        }
        else if (value is System.Collections.IList { Count: > 0 } many && many.OfType<Resource>().Any())
        {
            open ^= path == $"{RecipePath}.{nameof(TerrainRecipe.Steps)}";
            Rows.Add(new InspectorRow { Kind = RowKind.Info, Label = label, Depth = depth, Path = path, Slot = slot, CanOpen = true, IsOpen = open });
            for (var i = 0; open && i < many.Count; i++)
            {
                if (many[i] is Resource item)
                    BuildResource(new ItemSlot(slot, i), item, $"{i + 1}", depth + 1, $"{path}.{i}", _toggled.Contains($"{path}.{i}"));
            }
        }
        else if (slot.Type is { IsValueType: true, IsPrimitive: false, IsGenericType: false } && FieldSlot.Of(slot).ToArray() is { Length: > 0 } fields)
        {
            Rows.Add(new InspectorRow { Kind = RowKind.Info, Label = label, Depth = depth, Path = path, CanOpen = true, IsOpen = open });
            if (!open)
                return;
            foreach (var field in fields)
                Build(field, depth + 1, path);
        }
        else
        {
            Rows.Add(new InspectorRow { Kind = RowKind.Info, Label = label, Depth = depth, Path = path, Slot = slot });
        }
    }

    private void BuildColor(Slot slot, int depth, string path)
    {
        if (!_picked.TryGetValue(path, out var picked))
            _picked[path] = picked = new ColorSlot.Picked();
        foreach (var part in Enum.GetValues<ColorSlot.Part>())
        {
            Rows.Add(new InspectorRow
            {
                Kind = part == ColorSlot.Part.Hex ? RowKind.Text : RowKind.Numbers,
                Label = part.ToString(),
                Depth = depth,
                Path = $"{path}.{part}",
                CellCount = 1,
                Slot = new ColorSlot(slot, part, picked)
                {
                    Range = part switch { ColorSlot.Part.Hue => (0.0, 360.0), ColorSlot.Part.Saturation => (0.0, 1.0), _ => (0.0, slot.Type == typeof(System.Drawing.Color) ? 1.0 : 16.0) },
                },
            });
        }
    }

    // Its properties are changed for everybody who uses it, so it says how many that are.
    private void BuildResource(Slot slot, Resource? resource, string label, int depth, string path, bool open)
    {
        var users = slot is MaterialSlot && resource is Material material && _world is { } world ? MaterialSlot.CountUsers(world, material) : 0;
        var canOpen = resource is not null && depth < 8 && PropertySlot.Of(resource).Any();
        open &= canOpen;
        Rows.Add(new InspectorRow
        {
            Kind = RowKind.Info,
            Label = label,
            Depth = depth,
            Path = path,
            Slot = slot,
            CanOpen = canOpen,
            IsOpen = open,
            Action = slot is MaterialSlot && users > 1 ? "Make unique" : "",
        });
        if (!open)
            return;
        if (users > 1)
            Rows.Add(new InspectorRow { Kind = RowKind.Info, Label = $"Shared by {users} meshes", Depth = depth + 1, Path = $"{path}.shared" });
        foreach (var property in PropertySlot.Of(resource!))
            Build(property, depth + 1, path);
    }

    // LodBias is "Lod bias".
    private static string LabelOf(string name)
    {
        var text = new System.Text.StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var begins = i > 0 && char.IsUpper(name[i]) && (!char.IsUpper(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1])));
            if (begins)
                text.Append(' ');
            text.Append(begins && !(i + 1 < name.Length && char.IsUpper(name[i + 1])) ? char.ToLowerInvariant(name[i]) : name[i]);
        }

        return text.ToString();
    }

    // ── Their values ───────────────────────────────────────────────────────────

    // Whether a component is different from when its rows were read. The world's change ticks are of whole chunks.
    private bool HasChanged(World world, Archetype archetype)
    {
        foreach (var id in archetype.Ids)
        {
            var bytes = world.Bytes(_entity, id);
            if (!bytes.IsEmpty && (!_seen.TryGetValue(id, out var seen) || !bytes.SequenceEqual(seen)))
                return true;
        }

        return false;
    }

    private void ReadValues()
    {
        if (_world is { } world && _archetype is not null && world.IsAlive(_entity))
        {
            foreach (var id in _archetype.Ids)
            {
                var bytes = world.Bytes(_entity, id);
                if (_seen.TryGetValue(id, out var seen) && seen.Length == bytes.Length)
                    bytes.CopyTo(seen);
                else
                    _seen[id] = bytes.ToArray();
            }

            ReadReadOnly(world);
            if (Rows.Find(static row => row.Path == $"{RecipePath}:state") is { } state)
                state.Cells[0] = Recipes.Find(world, _entity) is { Status: { Length: > 0 } status } ? status : "as in its file";
        }

        foreach (var row in Rows)
        {
            if (row.Slot is { Exists: true } slot && row.Kind != RowKind.Head)
                Read(row, slot);
        }

        Version++;
    }

    private void ReadReadOnly(World world)
    {
        if (!Rows.Exists(static row => row.Kind == RowKind.Info && row.Slot is null && row.Cells[0].Length > 0))
            return;
        foreach (var component in WorldInspector.Describe(world, _entity))
        {
            foreach (var field in component.Fields)
                Rows.Find(row => row.Slot is null && row.Path == $"{component.Name}.{field.Name}")?.Cells[0] = field.Value;
        }
    }

    private void Read(InspectorRow row, Slot slot)
    {
        var value = slot.Get();
        switch (row.Kind)
        {
            case RowKind.Numbers:
                for (var i = 0; i < row.CellCount; i++)
                    row.Cells[i] = Numbers.Format(Numbers.Get(value!, i));
                break;
            case RowKind.Toggle:
                row.IsOn = value is true;
                break;
            case RowKind.Option:
                row.IsOn = Equals(value, row.Choice)
                    || (slot.Type.IsDefined(typeof(FlagsAttribute), inherit: false) && BitsOf(row.Choice!) is not 0 and var bit && (BitsOf(value!) & bit) == bit);
                break;
            case RowKind.Link:
                row.Cells[0] = value is Entity { IsNull: false } entity ? EntityList.NameOf(_world!, entity) : "none";
                break;
            case RowKind.Info when Colors.Is(slot):
                var rgba = Colors.Get(value!);
                row.Swatch = row.Cells[0] = Colors.ToHex(rgba);
                break;
            default:
                row.Cells[0] = value switch
                {
                    null => row.Kind == RowKind.Text ? "" : "none",
                    Resource { ResourcePath: { Length: > 0 } path } => System.IO.Path.GetFileName(path),
                    Resource resource => resource.GetType().Name,
                    IResourceHandle { Resource.ResourcePath: { Length: > 0 } path } => System.IO.Path.GetFileName(path),
                    System.Collections.ICollection many => $"{many.Count} items",
                    IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
                    _ => value.ToString() ?? "",
                };
                break;
        }
    }

    private static long BitsOf(object flags) => System.Type.GetTypeCode(flags.GetType()) == TypeCode.UInt64
        ? unchecked((long)Convert.ToUInt64(flags, CultureInfo.InvariantCulture))
        : Convert.ToInt64(flags, CultureInfo.InvariantCulture);
}
