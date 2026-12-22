using System.Runtime.CompilerServices;
using Friflo.Engine.ECS; // EntityStoreExtensions.CreateEntity
using ArchEntity = Arch.Core.Entity;
using ArchWorld = Arch.Core.World;
using FrifloEntity = Friflo.Engine.ECS.Entity;
using FrifloStore = Friflo.Engine.ECS.EntityStore;
using MfEntity = MainframeEngine.Ecs.Entity;
using MfWorld = MainframeEngine.Ecs.World;

namespace MainframeEngine.EcsComparison;

// The same components for all three: Friflo asks for the IComponent marker, which costs the others nothing.
internal struct C1 : IComponent { public int Value; }

internal struct C2 : IComponent { public int Value; }

internal struct C3 : IComponent { public int Value; }

internal struct Pad0 : IComponent { public int Value { get; set; } }

internal struct Pad1 : IComponent { public int Value { get; set; } }

internal struct Pad2 : IComponent { public int Value { get; set; } }

internal struct Pad3 : IComponent { public int Value { get; set; } }

/// <summary>
/// The loops every library runs over its columns, so that a result shows storage and queries, not the loop. Not inlined:
/// otherwise the JIT compiles each one per library, and worse inside a <c>foreach</c> that has something to dispose.
/// </summary>
internal static class Kernel
{
    // CA1517 misses writes through a ref element.
#pragma warning disable CA1517
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void One(Span<C1> a)
    {
        foreach (ref var x in a)
            x.Value++;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Two(Span<C1> a, ReadOnlySpan<C2> b)
    {
        b = b[..a.Length];
        for (var i = 0; i < a.Length; i++)
            a[i].Value += b[i].Value;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Three(Span<C1> a, ReadOnlySpan<C2> b, ReadOnlySpan<C3> c)
    {
        b = b[..a.Length];
        c = c[..a.Length];
        for (var i = 0; i < a.Length; i++)
            a[i].Value += b[i].Value + c[i].Value;
    }
#pragma warning restore CA1517
}

/// <summary>One library's world with the entities it made, in creation order.</summary>
internal interface ILibrary : IDisposable
{
    string Name { get; }

    int Count { get; }

    void Create1(int count);

    void Create2(int count);

    void Create3(int count);

    /// <summary>C1 and C2 with one of four extra components in turn: the same query over four archetypes.</summary>
    void CreateMixed(int count);

    void DeleteAll();

    void Iterate1();

    void Iterate2();

    void Iterate3();

    /// <summary>Adds C3 to every entity.</summary>
    void AddThird();

    /// <summary>Removes C3 from every entity.</summary>
    void RemoveThird();

    /// <summary>Reads C1 of every entity through its handle, in a shuffled order.</summary>
    int ReadShuffled(int[] order);
}

internal sealed class Mainframe : ILibrary
{
    private readonly MfWorld _world = new();
    private readonly MfEntity[] _entities = new MfEntity[1_000_000];

    public string Name => "Mainframe";

    public int Count { get; private set; }

    public void Create1(int count)
    {
        for (var i = 0; i < count; i++)
            _entities[Count++] = _world.Spawn(new C1 { Value = i });
    }

    public void Create2(int count)
    {
        for (var i = 0; i < count; i++)
            _entities[Count++] = _world.Spawn(new C1 { Value = i }, new C2 { Value = 1 });
    }

    public void Create3(int count)
    {
        for (var i = 0; i < count; i++)
            _entities[Count++] = _world.Spawn(new C1 { Value = i }, new C2 { Value = 1 }, new C3 { Value = 1 });
    }

    public void CreateMixed(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var a = new C1 { Value = i };
            var b = new C2 { Value = 1 };
            _entities[Count++] = (i & 3) switch
            {
                0 => _world.Spawn(a, b, new Pad0()),
                1 => _world.Spawn(a, b, new Pad1()),
                2 => _world.Spawn(a, b, new Pad2()),
                _ => _world.Spawn(a, b, new Pad3()),
            };
        }
    }

    public void DeleteAll()
    {
        for (var i = 0; i < Count; i++)
            _world.Despawn(_entities[i]);
        Count = 0;
    }

    public void Iterate1()
    {
        foreach (var chunk in _world.Query<C1>())
            Kernel.One(chunk.Column<C1>());
    }

    public void Iterate2()
    {
        foreach (var chunk in _world.Query<C1, C2>())
            Kernel.Two(chunk.Column<C1>(), chunk.ReadColumn<C2>());
    }

    public void Iterate3()
    {
        foreach (var chunk in _world.Query<C1, C2, C3>())
            Kernel.Three(chunk.Column<C1>(), chunk.ReadColumn<C2>(), chunk.ReadColumn<C3>());
    }

    public void AddThird()
    {
        for (var i = 0; i < Count; i++)
            _world.Add(_entities[i], new C3 { Value = 1 });
    }

    public void RemoveThird()
    {
        for (var i = 0; i < Count; i++)
            _world.Remove<C3>(_entities[i]);
    }

    public int ReadShuffled(int[] order)
    {
        var sum = 0;
        foreach (var i in order)
            sum += _world.Read<C1>(_entities[i]).Value;
        return sum;
    }

    public void Dispose() => _world.Dispose();
}

internal sealed class Friflo_ : ILibrary
{
    private readonly FrifloStore _store = new();
    private readonly FrifloEntity[] _entities = new FrifloEntity[1_000_000];
    private readonly ArchetypeQuery<C1> _one;
    private readonly ArchetypeQuery<C1, C2> _two;
    private readonly ArchetypeQuery<C1, C2, C3> _three;

    public Friflo_()
    {
        _one = _store.Query<C1>();
        _two = _store.Query<C1, C2>();
        _three = _store.Query<C1, C2, C3>();
    }

    /// <summary>Friflo finds component types by reflection, which NativeAOT has no use for: there they are named by hand.</summary>
    public static void RegisterForAot()
    {
        var aot = new NativeAOT();
        aot.RegisterComponent<C1>();
        aot.RegisterComponent<C2>();
        aot.RegisterComponent<C3>();
        aot.RegisterComponent<Pad0>();
        aot.RegisterComponent<Pad1>();
        aot.RegisterComponent<Pad2>();
        aot.RegisterComponent<Pad3>();
        aot.CreateSchema();
    }

    public string Name => "Friflo";

    public int Count { get; private set; }

    public void Create1(int count)
    {
        for (var i = 0; i < count; i++)
            _entities[Count++] = _store.CreateEntity(new C1 { Value = i });
    }

    public void Create2(int count)
    {
        for (var i = 0; i < count; i++)
            _entities[Count++] = _store.CreateEntity(new C1 { Value = i }, new C2 { Value = 1 });
    }

    public void Create3(int count)
    {
        for (var i = 0; i < count; i++)
            _entities[Count++] = _store.CreateEntity(new C1 { Value = i }, new C2 { Value = 1 }, new C3 { Value = 1 });
    }

    public void CreateMixed(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var a = new C1 { Value = i };
            var b = new C2 { Value = 1 };
            _entities[Count++] = (i & 3) switch
            {
                0 => _store.CreateEntity(a, b, new Pad0()),
                1 => _store.CreateEntity(a, b, new Pad1()),
                2 => _store.CreateEntity(a, b, new Pad2()),
                _ => _store.CreateEntity(a, b, new Pad3()),
            };
        }
    }

    public void DeleteAll()
    {
        for (var i = 0; i < Count; i++)
            _entities[i].DeleteEntity();
        Count = 0;
    }

    public void Iterate1()
    {
        foreach (var (a, _) in _one.Chunks)
            Kernel.One(a.Span);
    }

    public void Iterate2()
    {
        foreach (var (a, b, _) in _two.Chunks)
            Kernel.Two(a.Span, b.Span);
    }

    public void Iterate3()
    {
        foreach (var (a, b, c, _) in _three.Chunks)
            Kernel.Three(a.Span, b.Span, c.Span);
    }

    public void AddThird()
    {
        for (var i = 0; i < Count; i++)
            _entities[i].AddComponent(new C3 { Value = 1 });
    }

    public void RemoveThird()
    {
        for (var i = 0; i < Count; i++)
            _entities[i].RemoveComponent<C3>();
    }

    public int ReadShuffled(int[] order)
    {
        var sum = 0;
        foreach (var i in order)
            sum += _entities[i].GetComponent<C1>().Value;
        return sum;
    }

    public void Dispose()
    {
    }
}

internal sealed class Arch_ : ILibrary
{
    private readonly ArchWorld _world = ArchWorld.Create();
    private readonly ArchEntity[] _entities = new ArchEntity[1_000_000];
    private readonly Arch.Core.QueryDescription _one = new Arch.Core.QueryDescription().WithAll<C1>();
    private readonly Arch.Core.QueryDescription _two = new Arch.Core.QueryDescription().WithAll<C1, C2>();
    private readonly Arch.Core.QueryDescription _three = new Arch.Core.QueryDescription().WithAll<C1, C2, C3>();

    public string Name => "Arch";

    public int Count { get; private set; }

    public void Create1(int count)
    {
        for (var i = 0; i < count; i++)
            _entities[Count++] = _world.Create(new C1 { Value = i });
    }

    public void Create2(int count)
    {
        for (var i = 0; i < count; i++)
            _entities[Count++] = _world.Create(new C1 { Value = i }, new C2 { Value = 1 });
    }

    public void Create3(int count)
    {
        for (var i = 0; i < count; i++)
            _entities[Count++] = _world.Create(new C1 { Value = i }, new C2 { Value = 1 }, new C3 { Value = 1 });
    }

    public void CreateMixed(int count)
    {
        for (var i = 0; i < count; i++)
        {
            var a = new C1 { Value = i };
            var b = new C2 { Value = 1 };
            _entities[Count++] = (i & 3) switch
            {
                0 => _world.Create(a, b, new Pad0()),
                1 => _world.Create(a, b, new Pad1()),
                2 => _world.Create(a, b, new Pad2()),
                _ => _world.Create(a, b, new Pad3()),
            };
        }
    }

    public void DeleteAll()
    {
        for (var i = 0; i < Count; i++)
            _world.Destroy(_entities[i]);
        Count = 0;
    }

    public void Iterate1()
    {
        foreach (ref var chunk in _world.Query(in _one).GetChunkIterator())
            Kernel.One(chunk.GetSpan<C1>()[..chunk.Count]);
    }

    public void Iterate2()
    {
        foreach (ref var chunk in _world.Query(in _two).GetChunkIterator())
            Kernel.Two(chunk.GetSpan<C1>()[..chunk.Count], chunk.GetSpan<C2>());
    }

    public void Iterate3()
    {
        foreach (ref var chunk in _world.Query(in _three).GetChunkIterator())
            Kernel.Three(chunk.GetSpan<C1>()[..chunk.Count], chunk.GetSpan<C2>(), chunk.GetSpan<C3>());
    }

    public void AddThird()
    {
        for (var i = 0; i < Count; i++)
            _world.Add(_entities[i], new C3 { Value = 1 });
    }

    public void RemoveThird()
    {
        for (var i = 0; i < Count; i++)
            _world.Remove<C3>(_entities[i]);
    }

    public int ReadShuffled(int[] order)
    {
        var sum = 0;
        foreach (var i in order)
            sum += _world.Get<C1>(_entities[i]).Value;
        return sum;
    }

    public void Dispose() => ArchWorld.Destroy(_world);
}
