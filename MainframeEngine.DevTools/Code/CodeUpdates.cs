using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Reflection.Metadata;
using System.Runtime.CompilerServices;
using MainframeEngine.Ecs;

[assembly: MetadataUpdateHandler(typeof(MainframeEngine.DevTools.CodeUpdates))]

namespace MainframeEngine.DevTools;

/// <summary>
/// Follows .NET Hot Reload (<c>dotnet watch</c>, an IDE; docs/tools/code-reload.md#net-hot-reload), which replaces the bodies of methods in the running code by itself. A system
/// whose parameters changed is made again, so that the schedules know what it touches now, and one that is new is added.
/// </summary>
internal sealed class CodeUpdates : IDisposable
{
    private static readonly ConcurrentDictionary<CodeUpdates, byte> s_all = []; // one per running tree

    private readonly SceneTree _tree;
    private readonly ConcurrentQueue<Type[]> _pending = new();
    private bool _isSwapped;

    public CodeUpdates(SceneTree tree)
    {
        _tree = tree;
        s_all[this] = 0;
    }

    /// <summary>Whether the running code was updated since it was loaded.</summary>
    public bool HasChanged { get; private set; }

    /// <summary>The runtime calls this after an update, on a thread of its own.</summary>
    [SuppressMessage("CodeQuality", "IDE0051", Justification = "Called by the runtime.")]
    internal static void UpdateApplication(Type[]? types)
    {
        foreach (var updates in s_all.Keys)
        {
            updates._pending.Enqueue(types ?? []);
            updates._tree.Frames.Request();
        }
    }

    /// <summary>The code was replaced by <see cref="CodeSwap"/>: what .NET Hot Reload updates is not what runs.</summary>
    public void Swapped() => (_isSwapped, HasChanged) = (true, false);

    /// <summary>Between two frames.</summary>
    public void Apply()
    {
        while (_pending.TryDequeue(out var types))
        {
            RunSession.Current?.SkipAllocations();
            if (_isSwapped)
            {
                Log.Warning("[Code] .NET Hot Reload has updated the code that the game was started with, but reload.code has replaced that since: use reload.code for this change too.");
                continue;
            }

            HasChanged = true;
            try
            {
                Apply(types);
            }
            catch (Exception e) when (e is InvalidOperationException or TargetInvocationException)
            {
                Log.Warning($"[Code] The systems were left as they are: {(e as TargetInvocationException)?.InnerException?.Message ?? e.Message}");
            }
        }
    }

    public void Dispose() => s_all.TryRemove(this, out _);

    /// <summary>Applies an update of these types.</summary>
    internal void Apply(Type[] types)
    {
        foreach (var registration in types.Where(static type => type.Namespace == "MainframeEngine.Generated"))
        {
            // New components and resource types. The runtime calls a module initializer once only.
            foreach (var method in registration.GetMethods(TypeSwap.Declared).Where(static method => method.IsDefined(typeof(ModuleInitializerAttribute), inherit: false)))
                method.Invoke(null, null);
        }

        var systems = types.Where(static type => type.IsSubclassOf(typeof(EcsSystem)) && !type.IsAbstract && !type.ContainsGenericParameters).ToHashSet();
        var updated = 0;
        if (systems.Count > 0)
        {
            var schedules = _tree.Schedules;
            var running = schedules.Systems.ToArray();
            var replaced = running.Where(system => systems.Contains(system.GetType())).Select(static system => (Old: system, New: CodeSwap.Create(system.GetType()))).ToArray();
            var classes = running.Select(static system => system.GetType().DeclaringType).ToHashSet();
            var added = systems.Where(type => !Array.Exists(running, system => system.GetType() == type) && classes.Contains(type.DeclaringType)).Select(CodeSwap.Create).ToArray();
            Schedules.Check([.. running.Except(replaced.Select(static pair => pair.Old)), .. replaced.Select(static pair => pair.New), .. added]);
            foreach (var (old, next) in replaced)
            {
                for (var type = old.GetType(); type != typeof(EcsSystem); type = type.BaseType!)
                {
                    foreach (var field in type.GetFields(TypeSwap.Declared).Where(static field => !field.IsStatic && !CodeSwap.IsFetched(field.FieldType)))
                        field.SetValue(next, field.GetValue(old));
                }

                schedules.Put(next, schedules.Take(old), static events => events);
            }

            foreach (var system in added)
                schedules.Add(system);
            updated = replaced.Length + added.Length;
        }

        Log.Info($"[Code] .NET Hot Reload updated {string.Join(", ", types.Where(static type => !TypeSwap.IsCompilerGenerated(type)).Select(static type => type.Name))}{(updated > 0 ? FormattableString.Invariant($"; {updated} {(updated == 1 ? "system was" : "systems were")} made again") : "")}.");
        foreach (var type in types)
            RunSession.Current?.AddReload(type.FullName!);
    }
}
