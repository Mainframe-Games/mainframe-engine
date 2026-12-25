using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace MainframeEngine.DevTools;

/// <summary>Which type of the new build of a game takes the place of which one of the running code (docs/tools/code-reload.md). They go by their full name.</summary>
internal sealed partial class TypeSwap
{
    internal const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    private readonly Dictionary<Assembly, Assembly> _assemblies;
    private readonly Dictionary<Type, Type?> _types = [];
    private readonly Dictionary<Type, bool> _involved = [];

    /// <param name="assemblies">The new assembly for each old one.</param>
    public TypeSwap(IReadOnlyDictionary<Assembly, Assembly> assemblies) => _assemblies = new Dictionary<Assembly, Assembly>(assemblies);

    public IEnumerable<Assembly> Old => _assemblies.Keys;

    public IEnumerable<Assembly> New => _assemblies.Values;

    /// <summary>Whether a type is old code, or made with it, such as a list of it.</summary>
    public bool Involves(Type type)
    {
        if (_involved.TryGetValue(type, out var known))
            return known;
        var involved = type.HasElementType
            ? Involves(type.GetElementType()!)
            : _assemblies.ContainsKey(type.Assembly) || (type.IsGenericType && Array.Exists(type.GetGenericArguments(), Involves));
        return _involved[type] = involved;
    }

    /// <summary>What takes the place of a type: itself when it has nothing to do with old code, null when the new code does not have it.</summary>
    public Type? Map(Type type)
    {
        if (type.IsGenericParameter || !Involves(type))
            return type;
        if (!_types.TryGetValue(type, out var mapped))
            _types[type] = mapped = Find(type);
        return mapped;
    }

    /// <summary>The method that takes the place of an old one, or of a generic one with old types; null for none.</summary>
    public MethodInfo? Map(MethodInfo method)
    {
        if (method.DeclaringType is not { } declaring)
            return method; // made at run time
        if (method is { IsGenericMethod: true, IsGenericMethodDefinition: false })
        {
            var arguments = Array.ConvertAll(method.GetGenericArguments(), Map);
            return Map(method.GetGenericMethodDefinition()) is { } definition && !Array.Exists(arguments, static argument => argument is null)
                ? definition.MakeGenericMethod(arguments!)
                : null;
        }

        if (!Involves(declaring))
            return method;
        if (Map(declaring) is not { } type)
            return null;
        var candidates = type.GetMethods(Declared);
        if (type.Module == method.Module) // a generic type of the engine with an argument of the game
            return Array.Find(candidates, candidate => candidate.MetadataToken == method.MetadataToken);
        var key = Key(method.Name);
        var parameters = Array.ConvertAll(method.GetParameters(), parameter => Map(parameter.ParameterType));
        return Array.Find(
            candidates,
            candidate => candidate.IsStatic == method.IsStatic && Key(candidate.Name) == key && candidate.GetGenericArguments().Length == method.GetGenericArguments().Length
                && (method.IsGenericMethodDefinition
                    ? candidate.GetParameters().Length == parameters.Length
                    : candidate.GetParameters().Select(static parameter => parameter.ParameterType).SequenceEqual(parameters)));
    }

    private Type? Find(Type type)
    {
        if (type.IsSZArray)
            return Map(type.GetElementType()!)?.MakeArrayType();
        if (type.IsArray)
            return Map(type.GetElementType()!)?.MakeArrayType(type.GetArrayRank());
        if (type.IsPointer)
            return Map(type.GetElementType()!)?.MakePointerType();
        if (type.IsByRef)
            return Map(type.GetElementType()!)?.MakeByRefType();
        if (type is { IsGenericType: true, IsGenericTypeDefinition: false })
        {
            var arguments = Array.ConvertAll(type.GetGenericArguments(), Map);
            if (Map(type.GetGenericTypeDefinition()) is not { } definition || Array.Exists(arguments, static argument => argument is null))
                return null;
            try
            {
                return definition.MakeGenericType(arguments!);
            }
            catch (ArgumentException)
            {
                return null; // a constraint that the new type does not meet
            }
        }

        if (Key(type.Name) != type.Name && type.DeclaringType is { } outer)
            return Map(outer)?.GetNestedTypes(Declared).FirstOrDefault(candidate => IsSameNumbered(type, candidate));
        return _assemblies[type.Assembly].GetType(type.FullName!, throwOnError: false);
    }

    // The compiler numbers the classes of its closures and state machines by their place in the file, which any edit above them changes. They are told by the method that they are
    // of, and closures by what they hold as well.
    private static bool IsSameNumbered(Type old, Type candidate)
    {
        if (Key(old.Name) != Key(candidate.Name))
            return false;
        return !old.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal) || (Members(old).SetEquals(Members(candidate)) && Members(old).Count > 0);

        static HashSet<string> Members(Type type) =>
            [.. type.GetMethods(Declared).Select(static method => Key(method.Name)), .. type.GetFields(Declared).Select(static field => field.Name)];
    }

    /// <summary>The name of a member without the numbers that depend on where it is in its file: <c>&lt;Setup&gt;b__7_1</c> is the second lambda in Setup, whatever is above it.</summary>
    private static string Key(string name)
    {
        if (!name.StartsWith('<'))
            return name;
        name = Closure().Replace(Edit().Replace(name, ""), "<>c__DisplayClass");
        return LocalFunction().Replace(Lambda().Replace(StateMachine().Replace(name, ">d"), ">b_$1"), "|$1");
    }

    [GeneratedRegex(@"#\d+")] // of .NET Hot Reload
    private static partial Regex Edit();

    [GeneratedRegex(@"<>c__DisplayClass\d+_\d+")]
    private static partial Regex Closure();

    [GeneratedRegex(@">d__\d+")]
    private static partial Regex StateMachine();

    [GeneratedRegex(@">b__(?:\d+_)?(\d+)")]
    private static partial Regex Lambda();

    [GeneratedRegex(@"\|\d+_(\d+)")]
    private static partial Regex LocalFunction();

    internal static bool IsCompilerGenerated(Type type) => type.IsDefined(typeof(CompilerGeneratedAttribute), inherit: false) || type.Name.StartsWith('<');
}
