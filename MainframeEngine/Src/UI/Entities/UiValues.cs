using MainframeEngine.UI.Rml;

namespace MainframeEngine.Ecs;

/// <summary>
/// What a <see cref="UiPage"/> shows: named values that its document reads with <c>data-model="page"</c>, as in <c>{{ health }}</c>
/// (docs/ui/ui-of-entities.md#values). A control bound with <c>data-value</c> writes them too.
/// </summary>
public sealed class UiValues
{
    /// <summary>The <c>data-model</c> of the documents.</summary>
    public const string ModelName = "page";

    private readonly Dictionary<StringName, Value> _values = [];
    private readonly List<Value> _unbound = [];
    private RmlDataModel? _model;
    private bool _changed;

    internal UiValues()
    {
    }

    internal bool IsEmpty => _values.Count == 0;

    /// <summary>Has the page show <paramref name="value"/>. The same as before costs a comparison.</summary>
    /// <typeparam name="T"><c>bool</c>, <c>int</c>, <c>uint</c>, <c>long</c>, <c>float</c>, <c>double</c>, <c>string</c> or an enum; for a name always the same.</typeparam>
    /// <param name="name">What the document calls it.</param>
    /// <param name="value">What it is now.</param>
    public void Set<T>(StringName name, T value)
    {
        if (Find<Single<T>>(name) is not { } known)
        {
            RmlValue<T>.EnsureSupported();
            Add(new Single<T>(name) { Now = value });
            return;
        }

        if (EqualityComparer<T>.Default.Equals(known.Now, value))
            return;
        known.Now = value;
        known.Changed = _changed = true;
    }

    /// <summary>A value as it is now, which a control of the page may have changed; <c>default</c> when nobody has set it.</summary>
    /// <typeparam name="T">The type it was set with.</typeparam>
    /// <param name="name">What the document calls it.</param>
    public T? Get<T>(StringName name) => Find<Single<T>>(name) is { } known ? known.Now : default;

    /// <summary>A value as it is now, which a control of the page may have changed. When nobody has set it, it is <paramref name="start"/> from then on.</summary>
    /// <typeparam name="T">The type, as for <see cref="Set"/>.</typeparam>
    /// <param name="name">What the document calls it.</param>
    /// <param name="start">What a control shows first.</param>
    public T Get<T>(StringName name, T start)
    {
        if (Find<Single<T>>(name) is { } known)
            return known.Now;
        Set(name, start);
        return start;
    }

    /// <summary>
    /// The rows of a <c>data-for="row : name"</c>. Fill the list, and say so with <see cref="Changed"/>.
    /// </summary>
    /// <typeparam name="T">What a row is.</typeparam>
    /// <param name="name">What the document calls it.</param>
    /// <param name="type">What the members of a row are called; not needed for rows that are plain values. That of the first call counts.</param>
    public List<T> List<T>(StringName name, RmlStructType<T>? type = null)
    {
        if (Find<Rows<T>>(name) is { } known)
            return known.Items;
        if (type is null)
            RmlValue<T>.EnsureSupported();
        var rows = new Rows<T>(name, type);
        Add(rows);
        return rows.Items;
    }

    /// <summary>The rows of a <see cref="List{T}"/> are others now.</summary>
    /// <param name="name">What the document calls it.</param>
    public void Changed(StringName name)
    {
        if (_values.TryGetValue(name, out var value))
            value.Changed = _changed = true;
    }

    private T? Find<T>(StringName name)
        where T : Value
    {
        if (!_values.TryGetValue(name, out var value))
            return null;
        return value as T ?? throw new InvalidOperationException($"The page has '{name.Value}' as {value.Kind}; a name keeps its type.");
    }

    private void Add(Value value)
    {
        _values.Add(value.Name, value);
        _unbound.Add(value);
    }

    /// <summary>Has the document see what systems wrote. Main thread.</summary>
    internal void Show(UiView view)
    {
        if (_unbound.Count > 0)
        {
            _model ??= view.CreateDataModel(ModelName);
            foreach (var value in _unbound)
                value.Bind(_model);
            _unbound.Clear();
            view.ModelsChanged();
        }

        if (!_changed)
            return;
        _changed = false;
        foreach (var value in _values.Values)
        {
            if (value.Changed)
                _model!.Dirty(value.Name.Value);
            value.Changed = false;
        }
    }

    /// <summary>The document is closed; another one can show the values.</summary>
    internal void Release()
    {
        _model = null;
        _unbound.Clear();
        _unbound.AddRange(_values.Values);
    }

    private abstract class Value(StringName name)
    {
        public StringName Name => name;

        public bool Changed;

        public abstract string Kind { get; }

        public abstract void Bind(RmlDataModel model);
    }

    private sealed class Single<T>(StringName name) : Value(name)
    {
        public T Now = default!;

        public override string Kind => typeof(T).Name;

        public override void Bind(RmlDataModel model) =>
            model.Bind(Name.Value, this, static value => value.Now, static (value, now) => value.Now = now);
    }

    private sealed class Rows<T>(StringName name, RmlStructType<T>? type) : Value(name)
    {
        public readonly List<T> Items = [];

        public override string Kind => $"a list of {typeof(T).Name}";

        public override void Bind(RmlDataModel model)
        {
            if (type is null)
                model.BindList(Name.Value, Items);
            else
                model.BindList(Name.Value, Items, type);
        }
    }
}
