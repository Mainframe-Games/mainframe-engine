using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace MainframeEngine.DevTools;

/// <summary>
/// Gives the objects of old code successors made of the new code, and puts them wherever the old ones are referred to. It follows the references from what it is given, through objects
/// of the engine, of the game, and collections. Fields go by their name, as in <see cref="ComponentConversions"/>. A delegate goes on to the new version of its method.
/// </summary>
internal sealed class ObjectSwap
{
    private const BindingFlags Fields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    private readonly TypeSwap _types;
    private readonly HashSet<string> _notes;
    private readonly Dictionary<object, object?> _successors = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<(object From, object To)> _work = [];
    private readonly HashSet<object> _keyed = new(ReferenceEqualityComparer.Instance); // collections with a key that was replaced
    private readonly Dictionary<Type, FieldInfo[]> _fields = [];
    private readonly Dictionary<Type, bool> _holds = [];
    private readonly Dictionary<Type, (FieldInfo Old, FieldInfo New)[]> _pairs = [];
    private readonly Dictionary<Type, FieldInfo[]> _added = [];

    public ObjectSwap(TypeSwap types, HashSet<string> notes)
    {
        (_types, _notes) = (types, notes);
        Components = new ComponentConversions(types, Successor, notes);
    }

    public ComponentConversions Components { get; }

    /// <summary>Called with each object that is not old code, once.</summary>
    public Action<object>? Visited { get; set; }

    /// <summary>How many objects of old code got a successor.</summary>
    public int Count { get; private set; }

    /// <summary>Says what takes the place of an object, for those that the new code has made itself.</summary>
    public void Replace(object old, object next) => _successors[old] = next;

    /// <summary>
    /// Brings a field of an object that the new code has made itself, or a static one, along: it keeps what the new code gave it, and takes what the old one had where the new code
    /// gave it nothing (null, zero, an empty collection). So an edited value counts, and what the game has gathered since it started is not lost.
    /// </summary>
    public void Carry(FieldInfo old, object? from, FieldInfo next, object? to)
    {
        var (before, now) = (old.GetValue(from), next.GetValue(to));
        if (before is null || ReferenceEquals(before, now))
            return;
        var isObject = now is not null and not (string or Type or Delegate or ValueType) && now.GetType() == _types.Map(before.GetType());
        if (isObject && !_successors.ContainsKey(before) && (_types.Involves(before.GetType()) || IsCollection(now!)))
        {
            Replace(before, now!);
            if (now is Array array)
            {
                if (IsBlank(array) && array.Rank == 1)
                    _work.Enqueue((before, now));
            }
            else if (!IsCollection(now!))
            {
                foreach (var (field, match) in PairsOf(before.GetType(), now!.GetType()))
                    Carry(field, before, match, now);
            }
            else if (IsEmpty(now))
            {
                _work.Enqueue((before, now!));
            }
        }
        else if (!isObject && IsEmpty(now) && !(next.IsStatic && next.IsInitOnly))
        {
            Set(next, to, Successor(before));
        }
    }

    private static bool IsCollection(object value) => value is Array || (value is IEnumerable && value.GetType().Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true);

    private static bool IsEmpty(object? value) => value switch
    {
        null or "" => true,
        ValueType => value.Equals(RuntimeHelpers.GetUninitializedObject(value.GetType())),
        _ => IsCollection(value) && !((IEnumerable)value).GetEnumerator().MoveNext(),
    };

    private static bool IsBlank(Array array)
    {
        foreach (var element in array)
        {
            if (!IsEmpty(element))
                return false;
        }

        return true;
    }

    /// <summary>Follows the references from an object, and those from there. The object itself stays.</summary>
    public void Follow(object root)
    {
        Successor(root);
        while (_work.TryDequeue(out var next))
        {
            if (next.From is Array)
                Elements((Array)next.From, (Array)next.To);
            else if (ReferenceEquals(next.From, next.To))
                Rewrite(next.To);
            else
                Fill(next.From, next.To);
        }
    }

    /// <summary>To be called at the end: collections find what they have by its hash, which may be another now.</summary>
    public void Finish()
    {
        foreach (var collection in _keyed)
            Rehash(collection);
    }

    /// <summary>What takes the place of a value: itself, unless it is old code. Null when the new code has nothing for it.</summary>
    public object? Successor(object? value)
    {
        if (value is null or string)
            return value;
        if (value is Type type)
            return _types.Map(type) ?? type;
        var kind = value.GetType();
        if (kind.IsValueType)
            return Struct(value, kind);
        if (_successors.TryGetValue(value, out var known))
            return known;
        if (value is Delegate handler)
            return _successors[value] = Handler(handler);
        if (!_types.Involves(kind))
        {
            if (Follows(kind) && _seen.Add(value))
            {
                Visited?.Invoke(value);
                _work.Enqueue((value, value));
            }

            return value;
        }

        if (value is Task or Thread or Timer || value is IAsyncStateMachine)
        {
            _notes.Add($"a {Name(kind)} that had not finished goes on in the old code");
            return _successors[value] = null;
        }

        if (_types.Map(kind) is not { } next)
        {
            if (!TypeSwap.IsCompilerGenerated(kind))
                _notes.Add($"{Name(kind)} is gone");
            return _successors[value] = null;
        }

        var successor = value is Array array
            ? Array.CreateInstance(next.GetElementType()!, [.. Enumerable.Range(0, array.Rank).Select(array.GetLength)])
            : RuntimeHelpers.GetUninitializedObject(next);
        _successors[value] = successor;
        Count++;
        if (value is not Array)
            GC.SuppressFinalize(value); // what it owns is the successor's now
        _work.Enqueue((value, successor));
        return successor;
    }

    private static string Name(Type type) => type.FullName?.Split('[')[0] ?? type.Name;

    // The objects of other libraries (and of the runtime, such as threads) hold nothing of a game but what these collections do.
    private bool Follows(Type type) =>
        type.IsArray
            ? Holds(type.GetElementType()!)
            : type.Assembly.GetName().Name!.StartsWith("MainframeEngine", StringComparison.Ordinal)
                || type.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true
                || IsWeak(type)
                || (type.IsGenericType && (type.GetGenericTypeDefinition() == typeof(Lazy<>) || type.GetGenericTypeDefinition() == typeof(StrongBox<>)));

    private static bool IsWeak(Type type) => type.IsGenericType && type.GetGenericTypeDefinition() == typeof(WeakReference<>);

    // Whether a field of this type can lead to an object.
    private bool Holds(Type type)
    {
        if (type.IsPrimitive || type.IsPointer || type.IsFunctionPointer || type.IsByRefLike || type == typeof(string))
            return false;
        if (!type.IsValueType || _types.Involves(type))
            return true;
        if (type.IsEnum)
            return false;
        if (_holds.TryGetValue(type, out var known))
            return known;
        _holds[type] = false;
        return _holds[type] = Array.Exists(type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic), field => Holds(field.FieldType));
    }

    private FieldInfo[] FieldsOf(Type type)
    {
        if (_fields.TryGetValue(type, out var known))
            return known;
        var fields = new List<FieldInfo>();
        for (var level = type; level is not null && level != typeof(object); level = level.BaseType)
            fields.AddRange(level.GetFields(Fields).Where(field => Holds(field.FieldType)));
        return _fields[type] = [.. fields];
    }

    private object Struct(object value, Type kind)
    {
        if (!Holds(kind))
            return value;
        if (_types.Involves(kind))
        {
            if (_types.Map(kind) is not { } next)
                return value; // nothing can hold it
            if (kind.IsEnum && next.IsEnum)
                return ComponentConversions.ConvertEnum(value, next);
            if (ComponentConversions.IsUnmanaged(kind) && ComponentConversions.IsUnmanaged(next))
                return Components.Convert(value);
            var successor = Activator.CreateInstance(next)!;
            Copy(value, successor);
            return successor;
        }

        object? copy = null;
        foreach (var field in FieldsOf(kind))
        {
            var before = field.GetValue(value);
            var after = Successor(before);
            if (IsSame(before, after))
                continue;
            copy ??= RuntimeHelpers.GetObjectValue(value);
            field.SetValue(copy, after);
        }

        return copy ?? value;
    }

    // Structs come back as the same box when nothing in them changed.
    private static bool IsSame(object? before, object? after) => ReferenceEquals(before, after);

    private void Rewrite(object value)
    {
        if (IsWeak(value.GetType()))
        {
            RewriteWeak(value);
            return;
        }

        NoteKeys(value, value);
        foreach (var field in FieldsOf(value.GetType()))
        {
            var before = field.GetValue(value);
            var after = Successor(before);
            if (!IsSame(before, after))
                Set(field, value, after);
        }
    }

    private void RewriteWeak(object reference)
    {
        object?[] target = [null];
        if (!(bool)reference.GetType().GetMethod(nameof(WeakReference<object>.TryGetTarget))!.Invoke(reference, target)!)
            return;
        if (Successor(target[0]) is { } after && !ReferenceEquals(after, target[0]))
            reference.GetType().GetMethod(nameof(WeakReference<object>.SetTarget))!.Invoke(reference, [after]);
    }

    private void Elements(Array from, Array to)
    {
        if (!Holds(from.GetType().GetElementType()!))
        {
            if (!ReferenceEquals(from, to)) // one of the new code's own
                Array.Copy(from, to, Math.Min(from.Length, to.Length));
            return;
        }

        if (from.Rank == 1)
        {
            for (var i = 0; i < Math.Min(from.Length, to.Length); i++)
            {
                var before = from.GetValue(i);
                var after = Successor(before);
                if (!ReferenceEquals(from, to) || !IsSame(before, after))
                    Put(to, after, i);
            }

            return;
        }

        var index = new int[from.Rank];
        foreach (var before in from)
        {
            Put(to, Successor(before), index);
            for (var dimension = from.Rank - 1; dimension >= 0 && ++index[dimension] == from.GetLength(dimension); dimension--)
                index[dimension] = 0;
        }
    }

    private void Put(Array array, object? value, params int[] index)
    {
        var element = array.GetType().GetElementType()!;
        if (value is null ? !element.IsValueType || Nullable.GetUnderlyingType(element) is not null : element.IsInstanceOfType(value))
            array.SetValue(value, index);
        else if (value is not null)
            _notes.Add($"an element of a {Name(element)}[] was lost: {Name(value.GetType())} does not fit");
    }

    private void Fill(object from, object to)
    {
        NoteKeys(from, to);
        Copy(from, to);
    }

    private void Copy(object from, object to)
    {
        var type = from.GetType();
        foreach (var (old, next) in PairsOf(type, to.GetType()))
            Set(next, to, Successor(old.GetValue(from)));
        if (_added[type] is { Length: > 0 } added && !type.IsValueType)
            Start(added, to);
    }

    private (FieldInfo Old, FieldInfo New)[] PairsOf(Type type, Type nextType)
    {
        if (_pairs.TryGetValue(type, out var known))
            return known;
        var (old, next) = (AllFields(type), AllFields(nextType));
        var matches = new List<(FieldInfo Old, FieldInfo New)>();
        foreach (var field in old)
        {
            // The same level of the hierarchy first: base and derived class can have private fields of one name.
            var match = next.Find(other => other.Name == field.Name && other.DeclaringType == _types.Map(field.DeclaringType!)) ?? next.Find(other => other.Name == field.Name);
            if (match is not null)
                matches.Add((field, match));
        }

        _added[type] = [.. next.Where(field => !matches.Exists(match => match.New == field))];
        return _pairs[type] = [.. matches];
    }

    // What is new in a class starts as in a new object, if one can be made without knowing more.
    private void Start(FieldInfo[] added, object target)
    {
        var type = target.GetType();
        if (type.IsAbstract || type.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, []) is not { } constructor)
        {
            if (!TypeSwap.IsCompilerGenerated(type))
                _notes.Add($"{Name(type)}.{string.Join(", ", added.Select(static field => FieldName(field)))} starts empty: there is no constructor without parameters to ask");
            return;
        }

        try
        {
            var fresh = constructor.Invoke(null);
            GC.SuppressFinalize(fresh);
            foreach (var field in added)
                field.SetValue(target, field.GetValue(fresh));
        }
        catch (TargetInvocationException e)
        {
            _notes.Add($"{Name(type)}.{string.Join(", ", added.Select(static field => FieldName(field)))} starts empty: {e.InnerException?.Message}");
        }
    }

    private static string FieldName(FieldInfo field) => field.Name.StartsWith('<') ? field.Name[1..field.Name.IndexOf('>', StringComparison.Ordinal)] : field.Name;

    private static List<FieldInfo> AllFields(Type type)
    {
        var fields = new List<FieldInfo>();
        for (var level = type; level is not null && level != typeof(object); level = level.BaseType)
            fields.AddRange(level.GetFields(Fields).Where(static field => !field.FieldType.IsPointer && !field.FieldType.IsFunctionPointer && !field.FieldType.IsByRefLike));
        return fields;
    }

    /// <summary>Gives a field a value, as a number of another type if that is what it takes.</summary>
    internal bool Set(FieldInfo field, object? owner, object? value)
    {
        var type = field.FieldType;
        if (value is null)
        {
            if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
                return false;
        }
        else if (!type.IsInstanceOfType(value) && Nullable.GetUnderlyingType(type)?.IsInstanceOfType(value) != true)
        {
            if (value is not IConvertible || !type.IsPrimitive || !value.GetType().IsPrimitive)
            {
                _notes.Add($"{Name(field.DeclaringType!)}.{FieldName(field)} starts again: it was {value.GetType().Name} and is {type.Name}");
                return false;
            }

            try
            {
                value = Convert.ChangeType(value, type, System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (Exception e) when (e is OverflowException or InvalidCastException)
            {
                return false;
            }
        }

        field.SetValue(owner, value);
        return true;
    }

    private Delegate? Handler(Delegate handler)
    {
        var parts = handler.GetInvocationList();
        if (parts.Length == 1)
            return One(handler);
        var next = Array.ConvertAll(parts, One);
        return parts.SequenceEqual(next, ReferenceEqualityComparer.Instance) ? handler : Delegate.Combine(next);
    }

    private Delegate? One(Delegate handler)
    {
        var target = Successor(handler.Target);
        var method = _types.Map(handler.Method);
        var type = _types.Map(handler.GetType());
        if (type == handler.GetType() && ReferenceEquals(target, handler.Target) && method == handler.Method)
            return handler;
        Delegate? next = null;
        if (type is not null && method is not null && (target is not null || method.IsStatic))
            next = method.IsStatic ? Delegate.CreateDelegate(type, target, method, throwOnBindFailure: false) : Delegate.CreateDelegate(type, target!, method, throwOnBindFailure: false);
        if (next is null)
            _notes.Add($"a handler was dropped: {Name(handler.Method.DeclaringType!)}.{handler.Method.Name} is gone or another now");
        return next;
    }

    // ── Collections ──────────────────────────────────────────────────────────────────────────────────────────────

    // The successor of a key can have another hash.
    private void NoteKeys(object from, object to)
    {
        if (from is not IEnumerable || from.GetType() is not { IsGenericType: true } type)
            return;
        var definition = type.GetGenericTypeDefinition();
        var isDictionary = definition == typeof(Dictionary<,>) || definition == typeof(System.Collections.Concurrent.ConcurrentDictionary<,>);
        if ((!isDictionary && definition != typeof(HashSet<>)) || type.GetGenericArguments()[0] is not { } key || key == typeof(string) || !Holds(key))
            return;
        foreach (var known in isDictionary ? ((IDictionary)from).Keys : (IEnumerable)from)
        {
            if (ReferenceEquals(Successor(known), known))
                continue;
            _keyed.Add(to);
            return;
        }
    }

    private static void Rehash(object collection)
    {
        if (collection is IDictionary dictionary)
        {
            var entries = new List<DictionaryEntry>();
            foreach (DictionaryEntry entry in dictionary)
                entries.Add(entry);
            dictionary.Clear();
            foreach (var entry in entries)
                dictionary[entry.Key] = entry.Value;
            return;
        }

        var element = collection.GetType().GetGenericArguments()[0];
        typeof(ObjectSwap).GetMethod(nameof(RehashSet), TypeSwap.Declared)!.MakeGenericMethod(element).Invoke(null, [collection]);
    }

    private static void RehashSet<T>(HashSet<T> set)
    {
        var values = set.ToArray();
        set.Clear();
        set.UnionWith(values);
    }
}
