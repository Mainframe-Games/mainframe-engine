extern alias generators;

using System.Collections.Immutable;
using System.Runtime.CompilerServices;
using System.Text;
using generators::MainframeEngine.Generators;
using MainframeEngine.Ecs;
using MainframeEngine.Networking;
using MainframeEngine.Serialization;
using MainframeEngine.Tests.Scene;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace MainframeEngine.Tests.Project;

/// <summary>Compiles game-like sources with the engine's source generator into a dll on disk (the editor's build output).</summary>
internal static class GameCompiler
{
    private static readonly ImmutableArray<MetadataReference> References =
    [
        .. ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(p => MetadataReference.CreateFromFile(p)),
        MetadataReference.CreateFromFile(typeof(Resource).Assembly.Location),
    ];

    public static string Compile(string source, string assemblyName, string directory, params string[] referencePaths)
    {
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [CSharpSyntaxTree.ParseText(source, path: assemblyName + ".cs", encoding: Encoding.UTF8)],
            [.. References, .. referencePaths.Select(p => MetadataReference.CreateFromFile(p))],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new TypeRegistrationGenerator(), new ComponentGenerator(), new ReplicatedComponentGenerator(), new SystemGenerator());
        driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
        Assert.Empty(generatorDiagnostics);

        Directory.CreateDirectory(directory);
        var dll = Path.Combine(directory, assemblyName + ".dll");
        using (var image = File.Create(dll))
        using (var symbols = File.Create(Path.ChangeExtension(dll, ".pdb")))
        {
            var result = output.Emit(image, symbols, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            Assert.True(result.Success, string.Join('\n', result.Diagnostics));
        }

        return dll;
    }
}

/// <summary>
/// Collectible game-assembly loading: load → use (spawn, save and load scenes with game components and inline game resources) →
/// unload → the context is collected → reload a changed build. Serial: the type registry, loader cache and asset database are process-wide.
/// </summary>
[Collection(nameof(SerialResources))]
public sealed class GameAssemblyLoaderTests : IDisposable
{
    internal const string GameV1 = """
        using MainframeEngine;
        using MainframeEngine.Ecs;
        using MainframeEngine.Networking;

        namespace ReloadGame;

        public enum Mood { Calm, Angry }

        [Component]
        public struct ReloadPlayer
        {
            public float Speed;
            public Mood Mood;
            public ResourceHandle<ReloadStats> Stats;
        }

        [Replicated]
        public struct ReloadHealth
        {
            public int Points;
        }

        public sealed class ReloadStats : Resource
        {
            [Export] public int Armor { get; set; }
        }
        """;

    // v2: a new property; everything v1 saved still loads.
    private const string GameV2 = """
        using MainframeEngine;
        using MainframeEngine.Ecs;

        namespace ReloadGame;

        public enum Mood { Calm, Angry, Sleepy }

        [Component]
        public struct ReloadPlayer
        {
            public float Speed;
            public Mood Mood;
            public ResourceHandle<ReloadStats> Stats;
            public float Jump;
        }

        public sealed class ReloadStats : Resource
        {
            [Export] public int Armor { get; set; }
        }
        """;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "mf-alc-tests", Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previousAssets = AssetDatabase.Current;

    public GameAssemblyLoaderTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "project", AssetDatabase.ContentFolder));
        File.WriteAllText(ScenePath, Level);
        AssetDatabase.Current = new AssetDatabase(Path.Combine(_root, "project"));
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        AssetDatabase.Current = _previousAssets;
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string Build(string source, string version, string name = "ReloadGame") =>
        GameCompiler.Compile(source, name, Path.Combine(_root, "bin", version));

    private const string LevelUid = "scn_00000000a1c0";
    private string ScenePath => Path.Combine(_root, "project", "Assets", "Level.mfscene");

    private const string Level = """
        {
          "format": 3, "uid": "scn_00000000a1c0",
          "resources": { "Stats": { "type": "ReloadStats", "props": { "Armor": 7 } } },
          "entities": [{ "id": "player", "components": { "ReloadPlayer": { "Speed": 9, "Mood": "Angry", "Stats": { "res": "Stats" } } } }]
        }
        """;

    // Everything that touches game types lives in non-inlined helpers, so no stack slot of the test method keeps them.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void UseGameTypes()
    {
        var schema = ComponentSchemas.Find("ReloadPlayer")!;
        Assert.Contains(ReplicationRegistry.Components, component => component.Type.Assembly == schema.Type.Assembly);
        Assert.True(schema.Type.Assembly.IsCollectible);

        var tree = new SceneTree();
        tree.ChangeSceneToFile(ScenePath);
        tree.Tick(new GameTime { DeltaTime = 1f / 60f });
        AssertPlayer(tree, "Angry");
        tree.UnloadCurrentScene();
        Assert.False(ResourceLoader.IsCached(LevelUid));
        tree.Shutdown();
        ResourceLoader.Load<EntityScene>(ScenePath); // and it stays cached across the unload
    }

    // What is in the world is what the file says, resource and all.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertPlayer(SceneTree tree, string mood)
    {
        var saved = Encoding.UTF8.GetString(EntityScene.FromWorld(tree.World, new Dictionary<string, Entity> { ["player"] = tree.World.Resource<SceneEntities>()["player"] }).ToJson());
        Assert.Contains("\"Speed\": 9", saved, StringComparison.Ordinal);
        Assert.Contains($"\"Mood\": \"{mood}\"", saved, StringComparison.Ordinal);
        Assert.Contains("\"Armor\": 7", saved, StringComparison.Ordinal);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void AssertGameTypesGone()
    {
        Assert.Null(ComponentSchemas.Find("ReloadPlayer"));
        Assert.Null(TypeRegistry.Get("ReloadStats"));
        Assert.DoesNotContain(TypeRegistry.All, i => i.Type.Assembly.IsCollectible);
        Assert.False(ResourceLoader.IsCached(LevelUid));
    }

    // The v1 scene with the v2 types.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void UseV2()
    {
        Assert.True(ComponentSchemas.Find("ReloadPlayer")!.HasField("Jump"));
        var tree = new SceneTree();
        tree.ChangeSceneToFile(ScenePath);
        AssertPlayer(tree, "Angry");
        tree.Shutdown();
    }

    [Fact]
    public void LoadUseUnloadCollectAndReloadAChangedBuild()
    {
        var v1 = Build(GameV1, "v1");
        using var loader = new GameAssemblyLoader(v1);

        loader.Load();
        Assert.Equal(1, loader.Generation);
        Assert.True(loader.IsLoaded);
        UseGameTypes();

        Assert.True(loader.Unload(TimeSpan.FromSeconds(10)), "the unloaded game assembly was not collected");
        Assert.False(loader.IsLoaded);
        AssertGameTypesGone();

        // Rebuilt in place, over the loaded file (the loader read it into memory), with a new property.
        Assert.Equal(v1, GameCompiler.Compile(GameV2, "ReloadGame", Path.GetDirectoryName(v1)!));
        loader.Load();
        Assert.Equal(2, loader.Generation);
        UseV2();

        Assert.True(loader.Unload(TimeSpan.FromSeconds(10)));
        AssertGameTypesGone();
    }

    [Fact]
    public void ASceneOfAnUnloadedGameSaysWhichComponentIsMissing()
    {
        using var loader = new GameAssemblyLoader(Build(GameV1, "missing"));
        loader.Load();
        UseGameTypes();
        Assert.True(loader.Unload(TimeSpan.FromSeconds(10)));
        Assert.Contains("no component type is called 'ReloadPlayer'", Assert.Throws<InvalidDataException>(() => ResourceLoader.Load<EntityScene>(ScenePath)).Message, StringComparison.Ordinal);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LeakInto(List<object> holder) => holder.Add(TypeRegistry.Get("ReloadStats")!.CreateInstance());

    [Fact]
    public void AReferenceToGameCodeKeepsTheContextAliveAndIsReported()
    {
        using var loader = new GameAssemblyLoader(Build(GameV1, "leak"));
        loader.Load();
        var holder = new List<object>();
        LeakInto(holder);

        Assert.False(loader.Unload(TimeSpan.FromMilliseconds(500)));
        Assert.True(loader.LastUnloadedContext!.IsAlive);

        holder.Clear();
        Assert.True(GameAssemblyLoader.WaitForCollection(loader.LastUnloadedContext, TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void PrivateDependenciesLoadFromTheGameFolderIntoTheSameContext()
    {
        var bin = Path.Combine(_root, "bin", "deps");
        var dependency = GameCompiler.Compile("namespace Helpers; public static class Damage { public static int Double(int x) => x * 2; } public class HelperData : MainframeEngine.Resource { }", "ReloadHelpers", bin);
        var game = GameCompiler.Compile("""
            using MainframeEngine;
            namespace DepGame;
            public class DepData : Resource { [Export] public int Power { get; set; } = Helpers.Damage.Double(21); }
            """, "DepGame", bin, dependency);
        using var loader = new GameAssemblyLoader(game);
        loader.Load();

        Assert.Equal(42, UsePower());
        Assert.True(loader.Unload(TimeSpan.FromSeconds(10)));
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), a => a.GetName().Name == "ReloadHelpers" && !a.IsCollectible);
        Assert.Null(TypeRegistry.Get("HelperData")); // the dependency's types went too, and a later scan does not bring them back
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int UsePower()
    {
        var data = TypeRegistry.Get("DepData")!.CreateInstance();
        var power = (int)TypeRegistry.Get("DepData")!.FindProperty("Power")!.GetValue(data)!;
        Assert.NotNull(TypeRegistry.Get("HelperData")); // registered by a lookup-miss scan of the loaded dependency
        Assert.True(data.GetType().Assembly.IsCollectible);
        return power;
    }

    [Fact]
    public void MisuseIsReported()
    {
        using var missing = new GameAssemblyLoader(Path.Combine(_root, "nope", "Nope.dll"));
        Assert.Throws<FileNotFoundException>(() => missing.Load());
        Assert.True(missing.Unload()); // nothing loaded: nothing to do

        using var loader = new GameAssemblyLoader(Build(GameV1, "twice"));
        loader.Load();
        Assert.Throws<InvalidOperationException>(() => loader.Load());
        Assert.True(loader.Unload(TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public void BuildOutputDiscoveryFindsTheNewestAssembly()
    {
        var project = Path.Combine(_root, "MyGame");
        Directory.CreateDirectory(project);
        var csproj = Path.Combine(project, "MyGame.csproj");
        File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        Assert.Null(GameAssemblyLoader.FindBuildOutput(csproj));

        var old = Touch(Path.Combine(project, "bin", "Debug", "net9.0", "MyGame.dll"), DateTime.UtcNow.AddHours(-1));
        var current = Touch(Path.Combine(project, "bin", "Debug", "net11.0", "MyGame.dll"), DateTime.UtcNow);
        Touch(Path.Combine(project, "bin", "Debug", "net11.0", "ref", "MyGame.dll"), DateTime.UtcNow.AddHours(1));
        Touch(Path.Combine(project, "bin", "Release", "net11.0", "MyGame.dll"), DateTime.UtcNow.AddHours(2));

        Assert.Equal(current, GameAssemblyLoader.FindBuildOutput(csproj));
        Assert.Equal(current, GameAssemblyLoader.FindBuildOutput(project)); // the folder works too
        Assert.NotEqual(old, current);
        Assert.EndsWith(Path.Combine("Release", "net11.0", "MyGame.dll"), GameAssemblyLoader.FindBuildOutput(csproj, "Release"), StringComparison.Ordinal);

        File.WriteAllText(csproj, "<Project><PropertyGroup><AssemblyName>Renamed</AssemblyName></PropertyGroup></Project>");
        var renamed = Touch(Path.Combine(project, "bin", "Debug", "net11.0", "Renamed.dll"), DateTime.UtcNow);
        Assert.Equal(renamed, GameAssemblyLoader.FindBuildOutput(csproj));
    }

    private static string Touch(string path, DateTime time)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, [0]);
        File.SetLastWriteTimeUtc(path, time);
        return path;
    }
}

public sealed class DebouncerTests
{
    private static readonly DateTime T0 = new(2026, 10, 5, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ABurstIsReleasedOnceAfterTheQuietPeriod()
    {
        var debouncer = new Debouncer(TimeSpan.FromMilliseconds(300));
        debouncer.Notify("b.dll", T0);
        debouncer.Notify("a.dll", T0.AddMilliseconds(100));
        debouncer.Notify("b.dll", T0.AddMilliseconds(200));

        Assert.False(debouncer.TryFlush(T0.AddMilliseconds(450), out _)); // 250 ms since the last change
        Assert.True(debouncer.TryFlush(T0.AddMilliseconds(500), out var paths));
        Assert.Equal(["a.dll", "b.dll"], paths);
        Assert.False(debouncer.HasPending);
        Assert.False(debouncer.TryFlush(T0.AddSeconds(10), out _));
    }

    [Fact]
    public void ChangesDuringTheQuietPeriodPostponeIt()
    {
        var debouncer = new Debouncer(TimeSpan.FromMilliseconds(100));
        for (var i = 0; i < 10; i++)
        {
            debouncer.Notify("x", T0.AddMilliseconds(i * 50));
            Assert.False(debouncer.TryFlush(T0.AddMilliseconds(i * 50 + 60), out _));
        }

        Assert.True(debouncer.TryFlush(T0.AddMilliseconds(9 * 50 + 100), out var paths));
        Assert.Equal(["x"], paths);
    }

    [Fact]
    public void AThrowingHandlerDoesNotStopTheWatcher()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mf-watch", Guid.NewGuid().ToString("N"));
        var calls = 0;
        try
        {
            using var watcher = new DebouncedFileWatcher(directory, "*.txt", delay: TimeSpan.FromMilliseconds(100));
            watcher.Changed += _ =>
            {
                Interlocked.Increment(ref calls);
                throw new InvalidOperationException("handler bug");
            };
            Thread.Sleep(100);
            File.WriteAllText(Path.Combine(directory, "a.txt"), "1");
            Assert.True(Wait.Until(() => Volatile.Read(ref calls) >= 1, 10));
            Thread.Sleep(300);
            File.WriteAllText(Path.Combine(directory, "b.txt"), "2"); // still watching after the exception
            Assert.True(Wait.Until(() => Volatile.Read(ref calls) >= 2, 10));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void TheWatcherReportsABurstOfFileChangesOnce()
    {
        var directory = Path.Combine(Path.GetTempPath(), "mf-watch", Guid.NewGuid().ToString("N"));
        var batches = new List<IReadOnlyList<string>>();
        var ticks = T0.Ticks; // stands still, however long the machine takes to write the files and to report them
        try
        {
            using var watcher = new DebouncedFileWatcher(directory, "*.dll", recursive: true, TimeSpan.FromMilliseconds(400), () => new DateTime(Volatile.Read(ref ticks), DateTimeKind.Utc));
            watcher.Changed += paths =>
            {
                lock (batches)
                    batches.Add(paths);
            };
            Thread.Sleep(100); // let the OS watcher start (FSEvents on macOS)
            for (var i = 0; i < 5; i++)
                File.WriteAllText(Path.Combine(directory, "Game.dll"), "build " + i);
            File.WriteAllText(Path.Combine(directory, "Game.pdb"), "filtered out");
            Assert.True(Wait.Until(() => watcher.HasPending, 10));
            Thread.Sleep(200);
            lock (batches)
                Assert.Empty(batches); // the burst is not over

            Volatile.Write(ref ticks, T0.AddMilliseconds(400).Ticks);
            Assert.True(Wait.Until(() =>
            {
                lock (batches)
                    return batches.Count > 0;
            }, 10));
            Thread.Sleep(300);
            lock (batches)
            {
                Assert.Single(batches);
                Assert.Contains(batches[0], p => p.EndsWith("Game.dll", StringComparison.Ordinal));
                Assert.DoesNotContain(batches[0], p => p.EndsWith(".pdb", StringComparison.Ordinal));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
