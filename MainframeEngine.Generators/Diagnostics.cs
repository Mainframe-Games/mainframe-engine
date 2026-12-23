using Microsoft.CodeAnalysis;

namespace MainframeEngine.Generators;

internal static class Diagnostics
{
    private const string Category = "MainframeEngine.Serialization";

    public static readonly DiagnosticDescriptor ExportNotAccessible = new(
        "MFG001", "[Export] member is not accessible",
        "[Export] member '{0}' must be a non-static {1}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor UnsupportedExportType = new(
        "MFG002", "[Export] type is not serializable",
        "[Export] member '{0}' has type '{1}', which scenes cannot store (primitives, string, enums, vectors, " +
        "Quaternion, Color, Transform3D/2D, NodePath, Resource subclasses and arrays/List<T> of these)",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor SignalNotAccessible = new(
        "MFG003", "[Signal] event is not accessible",
        "[Signal] event '{0}' must be a non-static public or internal event{1}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor DuplicateTypeName = new(
        "MFG004", "Duplicate scene type name",
        "Scene type name '{0}' is used by more than one type in this assembly ({1}); rename one or add [TypeName(\"...\")]",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidMigration = new(
        "MFG005", "Invalid serialized migration",
        "[SerializedMigration] method '{0}' must be 'static void {0}(MainframeEngine.Serialization.PropertyBag)', public or internal{1}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor TypeNotAccessible = new(
        "MFG006", "Node or resource type is not accessible",
        "'{0}' declares [Export], [Signal], [Replicated] or [Rpc] members but cannot be registered: it must be public or internal and not nested in a private type{1}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor TranslatableNotString = new(
        "MFG010", "Translatable [Export] is not text",
        "[Export(Translatable = true)] member '{0}' has type '{1}'; only string, string[] and List<string> can be translated",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidAnimationMethod = new(
        "MFG011", "Invalid [AnimationMethod] method",
        "[AnimationMethod] method '{0}' {1}",
        Category, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidPackKey = new(
        "MFG012", "Invalid pack key",
        "MainframePackKey must be 32 bytes in base64 (mf-export passes the project's packKey); the game cannot read its encrypted Assets.mfpak",
        "MainframeEngine.Content", DiagnosticSeverity.Error, isEnabledByDefault: true);

    private const string NetCategory = "MainframeEngine.Networking";

    public static readonly DiagnosticDescriptor InvalidReplicated = new(
        "MFG007", "Invalid [Replicated] member",
        "[Replicated] member '{0}' {1}",
        NetCategory, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidRpc = new(
        "MFG008", "Invalid [Rpc] method",
        "[Rpc] method '{0}' {1}",
        NetCategory, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor TooManyReplicated = new(
        "MFG009", "Too many [Replicated] members",
        "'{0}' declares {1} [Replicated] members; a type may declare at most 64 (move some to a base or child node)",
        NetCategory, DiagnosticSeverity.Error, isEnabledByDefault: true);

    private const string EcsCategory = "MainframeEngine.Ecs";

    public static readonly DiagnosticDescriptor InvalidSystem = new(
        "MFG013", "Invalid [System] method",
        "[System] method '{0}' {1}",
        EcsCategory, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidSystemParameter = new(
        "MFG014", "Invalid [System] parameter",
        "[System] parameter '{0}' {1}",
        EcsCategory, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor CapturingLambdaInSystem = new(
        "MFG015", "Capturing lambda in a system",
        "The lambda in system '{0}' captures '{1}', which allocates on every call; make it static and pass what it needs, or write the loop out",
        EcsCategory, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor TagWithFields = new(
        "MFG016", "Tag with data",
        "Tag '{0}' has the field '{1}', but tags store no data and its value would be lost; remove the field, or remove ITag to make it a component",
        EcsCategory, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor InvalidComponent = new(
        "MFG017", "Invalid [Component] struct",
        "[Component] '{0}' {1}",
        EcsCategory, DiagnosticSeverity.Error, isEnabledByDefault: true);

    public static DiagnosticDescriptor ById(string id) => id switch
    {
        "MFG013" => InvalidSystem,
        "MFG014" => InvalidSystemParameter,
        "MFG017" => InvalidComponent,
        "MFG007" => InvalidReplicated,
        "MFG008" => InvalidRpc,
        "MFG009" => TooManyReplicated,
        "MFG001" => ExportNotAccessible,
        "MFG002" => UnsupportedExportType,
        "MFG003" => SignalNotAccessible,
        "MFG004" => DuplicateTypeName,
        "MFG005" => InvalidMigration,
        "MFG010" => TranslatableNotString,
        "MFG011" => InvalidAnimationMethod,
        "MFG012" => InvalidPackKey,
        _ => TypeNotAccessible,
    };
}
