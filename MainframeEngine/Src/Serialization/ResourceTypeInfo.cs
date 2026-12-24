namespace MainframeEngine.Serialization;

/// <summary>
/// Everything the readers and writers of files and an inspector need to know about a <see cref="Resource"/> type: its name in
/// files, a factory, its <see cref="ExportAttribute"/> properties (typed getter and setter delegates, hints, groups) and its
/// serialized version with migrations. Emitted by <c>MainframeEngine.Generators</c> for every resource type and registered
/// with <see cref="TypeRegistry"/> from a module initializer. Components have a <see cref="ComponentSchema"/>.
/// </summary>
public sealed class ResourceTypeInfo
{
    private readonly Func<object>? _factory;
    private readonly Lock _lock = new();
    private IReadOnlyList<ExportPropertyInfo>? _allProperties;
    private Dictionary<string, ExportPropertyInfo>? _propertiesByName;
    private IReadOnlyList<ExportPropertyInfo>? _translatable;
    private object? _defaultInstance;

    public ResourceTypeInfo(
        string name,
        Type type,
        Type? baseType,
        Func<object>? factory,
        ExportPropertyInfo[] properties,
        MigrationInfo[] migrations,
        int version,
        string? icon = null,
        EditorIconFamily iconFamily = EditorIconFamily.Inherit,
        string? description = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(name);
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(properties);
        ArgumentNullException.ThrowIfNull(migrations);
        ArgumentOutOfRangeException.ThrowIfLessThan(version, 1);

        Name = name;
        Type = type;
        BaseType = baseType;
        _factory = factory;
        DeclaredProperties = properties;
        Migrations = [.. migrations.OrderBy(m => m.FromVersion)];
        Version = version;
        Icon = string.IsNullOrEmpty(icon) ? null : icon;
        IconFamily = iconFamily;
        Description = string.IsNullOrEmpty(description) ? null : description;

        foreach (var p in properties)
            p.DeclaringType = this;
    }

    /// <summary>The type name written to files (class name unless <see cref="TypeNameAttribute"/>).</summary>
    public string Name { get; }

    public Type Type { get; }

    /// <summary>The CLR base type (its info is <see cref="Base"/> once registered).</summary>
    public Type? BaseType { get; }

    /// <summary>Info of the nearest registered base type.</summary>
    public ResourceTypeInfo? Base => BaseType is null ? null : TypeRegistry.GetNearest(BaseType);

    /// <summary>
    /// The editor icon declared on this type with <see cref="EditorIconAttribute"/> (a Tabler icon name), or null to use
    /// the nearest base type's (the editor resolves inheritance).
    /// </summary>
    public string? Icon { get; }

    /// <summary>The icon colour family declared on this type (<see cref="EditorIconFamily.Inherit"/>: the base type's).</summary>
    public EditorIconFamily IconFamily { get; }

    /// <summary>The type's XML doc <c>&lt;summary&gt;</c> as plain text (an inspector's description), or null.</summary>
    public string? Description { get; }

    /// <summary>It has no factory: abstract, or without a parameterless constructor.</summary>
    public bool IsAbstract => _factory is null;

    /// <summary>Current serialized layout version (<see cref="SerializedVersionAttribute"/>, default 1).</summary>
    public int Version { get; }

    /// <summary>Migrations declared on this type, ordered by <see cref="MigrationInfo.FromVersion"/>.</summary>
    public IReadOnlyList<MigrationInfo> Migrations { get; }

    /// <summary>Exported members declared on this type, in declaration order.</summary>
    public IReadOnlyList<ExportPropertyInfo> DeclaredProperties { get; }

    /// <summary>All exported members, base types first (a redeclared name replaces the base's).</summary>
    public IReadOnlyList<ExportPropertyInfo> Properties
    {
        get
        {
            if (_allProperties is not null)
                return _allProperties;
            lock (_lock)
            {
                if (_allProperties is not null)
                    return _allProperties;
                var list = new List<ExportPropertyInfo>(Base?.Properties ?? []);
                foreach (var p in DeclaredProperties)
                {
                    var existing = list.FindIndex(x => string.Equals(x.Name, p.Name, StringComparison.Ordinal));
                    if (existing >= 0)
                        list[existing] = p;
                    else
                        list.Add(p);
                }

                _propertiesByName = list.ToDictionary(p => p.Name, StringComparer.Ordinal);
                _allProperties = list;
                return list;
            }
        }
    }

    /// <summary>
    /// Exported members marked <see cref="ExportAttribute.Translatable"/> (base types first): the strings
    /// <c>mf-l10n</c> extracts from scenes and resources and checks against the translation template.
    /// </summary>
    public IReadOnlyList<ExportPropertyInfo> TranslatableProperties
    {
        get
        {
            if (_translatable is not null)
                return _translatable;
            var list = new List<ExportPropertyInfo>();
            foreach (var p in Properties)
            {
                if (p.Hints.Translatable)
                    list.Add(p);
            }

            _translatable = list;
            return list;
        }
    }

    public ExportPropertyInfo? FindProperty(string name)
    {
        _ = Properties;
        return _propertiesByName!.GetValueOrDefault(name);
    }

    /// <summary>A new instance (throws for abstract types).</summary>
    public object CreateInstance() =>
        _factory?.Invoke() ?? throw new InvalidOperationException($"'{Name}' is abstract or has no accessible parameterless constructor.");

    /// <summary>
    /// A pristine instance used to tell default from non-default property values when saving. Created once. Null for abstract types.
    /// </summary>
    public object? DefaultInstance
    {
        get
        {
            if (_defaultInstance is not null || _factory is null)
                return _defaultInstance;
            lock (_lock)
                return _defaultInstance ??= _factory();
        }
    }

    public override string ToString() => $"{Name} ({Type.FullName})";
}

/// <summary>Upgrades a type's serialized properties from <see cref="FromVersion"/> to the next version.</summary>
public sealed class MigrationInfo(int fromVersion, Action<PropertyBag> migrate)
{
    public int FromVersion { get; } = fromVersion;
    public Action<PropertyBag> Migrate { get; } = migrate ?? throw new ArgumentNullException(nameof(migrate));
}

/// <summary>
/// Inspector hints from <see cref="ExportAttribute"/>.
/// </summary>
public sealed record ExportHints
{
    public static readonly ExportHints None = new();

    public string? Range { get; init; }
    public string? File { get; init; }
    public bool Directory { get; init; }
    public bool Multiline { get; init; }

    /// <summary>Saved but hidden from the inspector (<see cref="ExportAttribute.Storage"/>).</summary>
    public bool Storage { get; init; }
    public bool Flags { get; init; }

    /// <summary>Player-facing text extracted for translation (<see cref="ExportAttribute.Translatable"/>).</summary>
    public bool Translatable { get; init; }

    /// <summary>The inspector icon (<see cref="ExportAttribute.Icon"/> or <see cref="EditorIconAttribute"/> on the member), or null.</summary>
    public string? Icon { get; init; }

    /// <summary>The member's XML doc <c>&lt;summary&gt;</c> as plain text (inspector tooltip), or null.</summary>
    public string? Description { get; init; }

    /// <summary>Parses <see cref="Range"/> (<c>"min,max[,step]"</c>).</summary>
    public bool TryGetRange(out double min, out double max, out double step)
    {
        min = max = step = 0;
        if (string.IsNullOrWhiteSpace(Range))
            return false;
        var parts = Range.Split(',', StringSplitOptions.TrimEntries);
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        if (parts.Length < 2
            || !double.TryParse(parts[0], System.Globalization.NumberStyles.Float, culture, out min)
            || !double.TryParse(parts[1], System.Globalization.NumberStyles.Float, culture, out max))
            return false;
        if (parts.Length > 2 && !double.TryParse(parts[2], System.Globalization.NumberStyles.Float, culture, out step))
            return false;
        return true;
    }
}
