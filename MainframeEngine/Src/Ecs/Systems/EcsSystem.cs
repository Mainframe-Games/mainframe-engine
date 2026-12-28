namespace MainframeEngine.Ecs;

/// <summary>
/// What a system touches, declared once when it is added to <see cref="Schedules"/>. The scheduler runs two systems
/// together only when neither writes what the other reads or writes.
/// </summary>
public sealed class SystemAccess
{
    internal readonly List<int> Reads = [];
    internal readonly List<int> Writes = [];
    internal readonly List<int> LookupReads = [];
    internal readonly List<int> LookupWrites = [];
    internal readonly List<int> ResourceReads = [];
    internal readonly List<int> ResourceWrites = [];
    internal readonly List<int> With = [];
    internal readonly List<int> Without = [];
    internal readonly List<string> After = [];
    internal readonly List<string> Before = [];

    internal bool UsesCommands { get; private set; }

    internal bool TakesWorld { get; private set; }

    /// <summary>The system reads component <typeparamref name="T"/> of the entities it visits.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public SystemAccess Read<T>()
        where T : unmanaged
    {
        Reads.Add(ComponentType<T>.Id);
        return this;
    }

    /// <summary>The system writes component <typeparamref name="T"/> of the entities it visits.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public SystemAccess Write<T>()
        where T : unmanaged
    {
        Writes.Add(ComponentType<T>.Id);
        return this;
    }

    /// <summary>The system reads component <typeparamref name="T"/> of other entities, through a <see cref="Lookup{T}"/>. It says nothing about which ones it visits.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public SystemAccess LooksUp<T>()
        where T : unmanaged
    {
        LookupReads.Add(ComponentType<T>.Id);
        return this;
    }

    /// <summary>The system writes component <typeparamref name="T"/> of other entities, through a <see cref="LookupMut{T}"/>. It says nothing about which ones it visits.</summary>
    /// <typeparam name="T">The component type.</typeparam>
    public SystemAccess LooksUpToWrite<T>()
        where T : unmanaged
    {
        LookupWrites.Add(ComponentType<T>.Id);
        return this;
    }

    /// <summary>The system visits only entities with component or tag <typeparamref name="T"/>, without reading it.</summary>
    /// <typeparam name="T">The component or tag type.</typeparam>
    public SystemAccess Has<T>()
        where T : unmanaged
    {
        With.Add(ComponentType<T>.Id);
        return this;
    }

    /// <summary>The system skips entities with component or tag <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The component or tag type.</typeparam>
    public SystemAccess HasNot<T>()
        where T : unmanaged
    {
        Without.Add(ComponentType<T>.Id);
        return this;
    }

    /// <summary>The system reads the world resource <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The resource type.</typeparam>
    public SystemAccess ReadResource<T>()
    {
        ResourceReads.Add(ResourceType<T>.Id);
        return this;
    }

    /// <summary>The system writes the world resource <typeparamref name="T"/>.</summary>
    /// <typeparam name="T">The resource type.</typeparam>
    public SystemAccess WriteResource<T>()
    {
        ResourceWrites.Add(ResourceType<T>.Id);
        return this;
    }

    /// <summary>The system reads events of type <typeparamref name="T"/>, through <see cref="EcsSystem.ReadEvents{T}"/>.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    public SystemAccess ReadsEvents<T>() => ReadResource<Events<T>>();

    /// <summary>The system sends events of type <typeparamref name="T"/>, through <see cref="World.EventWriter{T}"/>.</summary>
    /// <typeparam name="T">The event type.</typeparam>
    public SystemAccess SendsEvents<T>() => WriteResource<Events<T>>();

    /// <summary>The system records structural changes in its <see cref="EcsSystem.Commands"/>.</summary>
    public SystemAccess Commands()
    {
        UsesCommands = true;
        return this;
    }

    /// <summary>
    /// The system does anything with the <see cref="EcsSystem.World"/>, structural changes too. It runs alone on the calling thread, once, after the commands of the
    /// systems before it. It can declare resources, events and commands besides, but no components.
    /// </summary>
    public SystemAccess WholeWorld()
    {
        TakesWorld = true;
        return this;
    }

    /// <summary>The system runs after the system named <paramref name="system"/> (<see cref="EcsSystem.Name"/>) and sees its commands applied.</summary>
    public SystemAccess RunsAfter(string system)
    {
        After.Add(system);
        return this;
    }

    /// <summary>The system runs before the system named <paramref name="system"/>, which sees its commands applied.</summary>
    public SystemAccess RunsBefore(string system)
    {
        Before.Add(system);
        return this;
    }

    internal bool HasQuery => Reads.Count + Writes.Count + With.Count > 0;

    /// <summary>One thread, chunks in order: recorded commands and writes to resources and other entities must not depend on thread timing.</summary>
    internal bool Sequential => UsesCommands || ResourceWrites.Count > 0 || LookupWrites.Count > 0;

    internal bool ConflictsWith(SystemAccess other) =>
        TakesWorld || other.TakesWorld
        || (UsesCommands && other.UsesCommands)
        || WritesWhatIsUsedBy(other) || other.WritesWhatIsUsedBy(this)
        || Overlaps(ResourceWrites, other.ResourceWrites) || Overlaps(ResourceWrites, other.ResourceReads)
        || Overlaps(ResourceReads, other.ResourceWrites);

    private bool WritesWhatIsUsedBy(SystemAccess other) => IsUsedBy(Writes, other) || IsUsedBy(LookupWrites, other);

    private static bool IsUsedBy(List<int> written, SystemAccess other) =>
        Overlaps(written, other.Writes) || Overlaps(written, other.Reads) || Overlaps(written, other.LookupReads) || Overlaps(written, other.LookupWrites);

    private static bool Overlaps(List<int> a, List<int> b)
    {
        foreach (var id in a)
        {
            if (b.Contains(id))
                return true;
        }

        return false;
    }
}

/// <summary>
/// One system of a <see cref="Schedules"/>: what it touches and the code that runs on each chunk of its entities. The
/// source generator writes one per <see cref="SystemAttribute"/> method; hand-written ones are for engine code that
/// needs more than the generator offers. An instance belongs to one <see cref="Schedules"/>.
/// </summary>
public abstract class EcsSystem
{
    internal readonly SystemAccess Access = new();
    internal Query? Query;
    internal ChunkView[] Slices = new ChunkView[16];
    internal int SliceCount;
    internal int SlicesPerJob = 1;
    internal IJobChunk? Job;
    internal ProfilerMarker Marker;
    internal Schedules? Owner;

    internal ulong LastRun;
    internal ulong RunTick;
    internal Commands? Buffer;
    internal readonly List<IEventCursor> Cursors = [];

    /// <summary>The system's unique name, used for ordering and in the profiler: <c>Namespace.Class.Method</c> for generated systems.</summary>
    public abstract string Name { get; }

    /// <summary>The schedule the system runs in.</summary>
    public abstract Schedule Schedule { get; }

    /// <summary>
    /// The change tick this system last ran at, 0 before its first run: pass it to
    /// <see cref="ChunkView.HasChanged{T}"/> to skip chunks nothing wrote since.
    /// </summary>
    protected ulong LastRunTick => LastRun;

    /// <summary>
    /// The system's own command buffer, applied at the next sync point. Only for systems that declared
    /// <see cref="SystemAccess.Commands"/>.
    /// </summary>
    protected Commands Commands =>
        Buffer ?? throw new InvalidOperationException($"System {Name} uses Commands without declaring access.Commands() in Describe.");

    /// <summary>The world, for a system that runs alone. Only for systems that declared <see cref="SystemAccess.WholeWorld"/>.</summary>
    protected World World =>
        Access.TakesWorld ? Owner!.World : throw new InvalidOperationException($"System {Name} uses World without declaring access.WholeWorld() in Describe.");

    /// <summary>Declares what the system touches. Called once.</summary>
    protected abstract void Describe(SystemAccess access);

    /// <summary>Called once, when the system is added to the <see cref="Schedules"/> of <paramref name="world"/>: where it opens the events it reads.</summary>
    protected virtual void Attach(World world)
    {
    }

    /// <summary>
    /// A cursor for the events the system reads from now on, for <see cref="Attach"/>. Only for systems that declared
    /// <see cref="SystemAccess.ReadsEvents{T}"/>. The <see cref="Schedules"/> moves it on after each run.
    /// </summary>
    /// <typeparam name="T">The event type.</typeparam>
    protected EventCursor<T> ReadEvents<T>(World world)
    {
        ArgumentNullException.ThrowIfNull(world);
        var cursor = new EventCursor<T>(world.EventsOf<T>(), ofSystem: true);
        Cursors.Add(cursor);
        return cursor;
    }

    /// <summary>Fetches what the system needs from the world (its resources) before each run. On the main thread.</summary>
    protected virtual void Bind(World world)
    {
    }

    /// <summary>
    /// Runs the system on one chunk of its entities, or on some rows of a large one; once per run, with a <c>default</c> chunk, when the system
    /// declared no components. May run on any thread, on several chunks at once unless the system records commands or
    /// writes a resource. Must not allocate.
    /// </summary>
    protected abstract void Execute(ChunkView chunk);

    internal void DescribeAccess() => Describe(Access);

    internal void AttachTo(World world) => Attach(world);

    internal void BindTo(World world) => Bind(world);

    internal void ExecuteChunk(ChunkView chunk)
    {
        try
        {
            Execute(chunk);
        }
        catch (Exception e) when (CrashContext.NoteSystem(this, e))
        {
            // Never reached: the filter only notes the system for a crash report, before the stack unwinds.
        }
    }
}
