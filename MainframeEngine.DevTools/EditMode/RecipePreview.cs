using System.Diagnostics;
using System.Globalization;
using MainframeEngine.Ecs;
using MainframeEngine.Serialization;

namespace MainframeEngine.DevTools;

/// <summary>
/// Makes a terrain again while its recipe is changed (docs/tools/edit-mode.md#terrain-recipes): with a quarter of the points while a slider moves, then with all. The terrain that the game
/// had stays as it is, and comes back when the recipe is as it was. What is kept is written to its files once it is done.
/// </summary>
internal sealed class RecipePreview(SceneTree tree) : IDisposable
{
    private const int Coarser = 4;
    private const int FewestQuads = 64; // on a side: a chunk

    private readonly Dictionary<string, Land?> _lands = new(StringComparer.Ordinal); // by the path of the recipe
    private int _looked = -1;

    /// <summary>A terrain with its recipe.</summary>
    internal sealed class Land(string path, TerrainRecipe recipe, TerrainData data)
    {
        /// <summary>That of the recipe.</summary>
        public string Path => path;

        public TerrainRecipe Recipe => recipe;

        /// <summary>What its files have.</summary>
        public TerrainData Kept { get; set; } = data;

        public string KeptMark { get; set; } = "";

        /// <summary>What is in the world.</summary>
        public TerrainData Shown { get; set; } = data;

        public string ShownMark { get; set; } = "";

        public bool IsRough { get; set; }

        /// <summary>The recipe as it is now.</summary>
        public string Mark { get; set; } = "";

        /// <summary>What went wrong with a recipe, which is not tried again.</summary>
        public string FailedMark { get; set; } = "";

        /// <summary>It goes to the files as soon as all of it is there.</summary>
        public bool IsToSave { get; set; }

        public Work? Work { get; set; }

        /// <summary>What it is doing, to be read in the inspector.</summary>
        public string Status { get; set; } = "";
    }

    internal sealed record Work(string Mark, bool IsRough, Task<TerrainData> Task, CancellationTokenSource Cancel, Stopwatch Clock);

    /// <summary>There is something to wait for: a terrain is being made that is to be saved, or that is only rough yet.</summary>
    public bool IsBusy
    {
        get
        {
            foreach (var land in _lands.Values)
            {
                if (land is not null && (land.Work is not null || land.IsToSave || land.IsRough))
                    return true;
            }

            return false;
        }
    }

    /// <summary>The terrain of an entity, when it was generated from a recipe that the game has as a file.</summary>
    public Land? Find(World world, Entity entity)
    {
        if (!world.TryGet<Terrain>(entity, out var terrain) || terrain.Data.Value is not { } data || GeneratedTerrain.RecipePathOf(data) is not { } path)
            return null;
        if (_lands.TryGetValue(path, out var known) && (known is null || ReferenceEquals(known.Shown, data) || ReferenceEquals(known.Kept, data)))
            return known;
        Land? land = null;
        try
        {
            if (ResourceLoader.Exists(path) && ResourceLoader.Load(path) is TerrainRecipe recipe)
            {
                land = new Land(path, recipe, data) { KeptMark = MarkOf(recipe) };
                (land.Mark, land.ShownMark) = (land.KeptMark, land.KeptMark);
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or InvalidOperationException or System.Text.Json.JsonException)
        {
            Log.Warning($"[Edit] The recipe {path} cannot be read: {e.Message}");
        }

        return _lands[path] = land;
    }

    /// <summary>Goes on with what is to be made.</summary>
    /// <param name="version">Another number when a recipe may have changed.</param>
    /// <param name="moving">A slider is held.</param>
    /// <returns>True when there is something else to show.</returns>
    public bool Update(int version, bool moving)
    {
        var changed = false;
        var look = version != _looked;
        _looked = version;
        foreach (var land in _lands.Values)
        {
            if (land is null)
                continue;
            if (look)
                land.Mark = MarkOf(land.Recipe);
            var status = land.Status;
            changed |= Update(land, moving);
            changed |= status != land.Status;
        }

        return changed;
    }

    /// <summary>The files of these recipes have what was changed: their terrains follow when they are done.</summary>
    public void Keep(IEnumerable<string> files)
    {
        foreach (var file in files)
        {
            if (_lands.GetValueOrDefault(file) is { } land)
                (land.Mark, land.IsToSave) = (MarkOf(land.Recipe), true);
        }
    }

    // Returns true when another terrain is in the world.
    private bool Update(Land land, bool moving)
    {
        var shows = false;
        if (land.Work is { Task.IsCompleted: true } done)
        {
            land.Work = null;
            shows = Take(land, done);
            done.Cancel.Dispose();
        }

        if (land.Mark == land.KeptMark)
        {
            land.Work?.Cancel.Cancel();
            land.IsToSave = false;
            if (!ReferenceEquals(land.Shown, land.Kept))
            {
                Show(land, land.Kept, land.KeptMark, rough: false);
                shows = true;
            }

            land.Status = "";
            return shows;
        }

        if (land.Work is { } work)
        {
            if (work.Mark != land.Mark && !(work.IsRough && moving)) // while it moves, a land that is a little behind is better than none
                work.Cancel.Cancel();
            return shows;
        }

        if (land.FailedMark == land.Mark)
        {
            land.IsToSave = false;
            return shows;
        }

        if (land.ShownMark != land.Mark && RoughSpacing(land.Recipe) is { } spacing)
            Begin(land, spacing);
        else if (!moving && (land.ShownMark != land.Mark || land.IsRough))
            Begin(land, null);
        else if (land.IsToSave && land.ShownMark == land.Mark && !land.IsRough)
            Save(land);
        return shows;
    }

    private void Begin(Land land, float? spacing)
    {
        var recipe = (TerrainRecipe)land.Recipe.Duplicate(deep: true); // it is changed meanwhile
        var (kept, cancel) = (land.Kept, new CancellationTokenSource());
        var folder = kept.LayerFolder!;
        var like = LikeOf(land);
        var token = cancel.Token;
        land.Status = spacing is null ? land.IsToSave ? "making all of it, then saving" : "rough, making all of it" : "making it";
        land.Work = new Work(land.Mark, spacing is not null, Task.Run(
            () =>
            {
                switch (GeneratedTerrain.LossOf(recipe, kept, folder))
                {
                    case TerrainLoss.Heights:
                        throw new InvalidOperationException("the heights were changed by hand, which this would undo");
                    case TerrainLoss.Paint:
                        throw new InvalidOperationException("the surfaces were painted by hand, which this would undo");
                    case TerrainLoss.Size:
                        throw new InvalidOperationException("with another size, what is painted would be lost");
                }

                recipe.VertexSpacing = spacing ?? recipe.VertexSpacing;
                var made = GeneratedTerrain.Make(recipe, spacing is null ? kept : null, folder, out var report, token);
                token.ThrowIfCancellationRequested();
                made.ResourceName = recipe.ResourceName;
                Terrains.Prepare(made, like, token);
                return made;
            },
            token), cancel, Stopwatch.StartNew());
    }

    private bool Take(Land land, Work work)
    {
        try
        {
            var made = work.Task.GetAwaiter().GetResult();
            if (work.Mark != land.Mark && !work.IsRough)
                return false;
            Show(land, made, work.Mark, work.IsRough);
            land.Status = work.IsRough ? "rough" : string.Create(CultureInfo.InvariantCulture, $"made in {work.Clock.Elapsed.TotalSeconds:0.0} s");
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception e) when (e is InvalidOperationException or InvalidDataException or IOException or ArgumentException or AggregateException or NotSupportedException)
        {
            land.FailedMark = work.Mark;
            land.Status = $"not made: {(e as AggregateException)?.GetBaseException().Message ?? e.Message}";
            Log.Warning($"[Edit] The terrain of {land.Path} was {land.Status}.");
            return false;
        }
    }

    private void Show(Land land, TerrainData data, string mark, bool rough)
    {
        if (!ReferenceEquals(data, land.Kept))
            (data.ResourcePath, data.Uid) = (land.Kept.ResourcePath, land.Kept.Uid); // what refers to it means the file
        if (tree.WorldOrNull is { } world)
        {
            foreach (var chunk in world.Query<Terrain>())
            {
                foreach (ref readonly var terrain in chunk.ReadColumn<Terrain>())
                {
                    if (!ReferenceEquals(terrain.Data.Value, land.Shown) && !ReferenceEquals(terrain.Data.Value, land.Kept))
                        continue;
                    foreach (ref var it in chunk.Column<Terrain>())
                    {
                        if (ReferenceEquals(it.Data.Value, land.Shown) || ReferenceEquals(it.Data.Value, land.Kept))
                            it.Data = ResourceHandle.Of(data);
                    }

                    break;
                }
            }
        }

        (land.Shown, land.ShownMark, land.IsRough) = (data, mark, rough);
    }

    // To where the game reads it, and from there to the project.
    private void Save(Land land)
    {
        land.IsToSave = false;
        var (data, path) = (land.Shown, land.Kept.ResourcePath!);
        var folder = Path.GetDirectoryName(AssetDatabase.Current.ToAbsolutePath(path))!;
        var source = AssetHotReload.Of(tree)?.SourceOf(path) is { } file ? Path.GetDirectoryName(file) : null;
        try
        {
            var before = Directory.GetFiles(folder).Select(Path.GetFileName).ToArray();
            data.SaveLayers(folder);
            data.LayerFolder = null; // that of its path
            ResourceSaver.Save(data, path);
            if (source is not null && !string.Equals(Path.GetFullPath(source), Path.GetFullPath(folder), StringComparison.Ordinal))
            {
                foreach (var now in Directory.GetFiles(folder))
                    File.Copy(now, Path.Combine(source, Path.GetFileName(now)), overwrite: true);
                foreach (var gone in before.Where(name => !File.Exists(Path.Combine(folder, name!))))
                    File.Delete(Path.Combine(source, gone!));
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            land.Status = $"not saved: {e.Message}";
            Log.Warning($"[Edit] The terrain of {land.Path} was {land.Status}. `mfe terrain generate` makes it from the recipe, which is saved.");
            return;
        }

        (land.Kept, land.KeptMark) = (data, land.ShownMark);
        land.Status = "saved";
        Log.Info($"[Edit] The terrain of {land.Path} is made anew and written to {path}.");
    }

    // The settings of an entity that has it.
    private Terrain LikeOf(Land land)
    {
        if (tree.WorldOrNull is { } world)
        {
            foreach (var chunk in world.Query<Terrain>())
            {
                foreach (ref readonly var terrain in chunk.ReadColumn<Terrain>())
                {
                    if (ReferenceEquals(terrain.Data.Value, land.Shown))
                        return terrain;
                }
            }
        }

        return new Terrain();
    }

    // Null when the terrain is so small that all of it is made at once.
    private static float? RoughSpacing(TerrainRecipe recipe)
    {
        var spacing = recipe.VertexSpacing * Coarser;
        return spacing > 0f && recipe.SizeMeters % (FewestQuads * spacing) == 0f ? spacing : null;
    }

    private static string MarkOf(TerrainRecipe recipe) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(new SceneWriter().WriteResource(recipe, "")));

    /// <summary>The game ends: finishes what is to be saved.</summary>
    public void Dispose()
    {
        foreach (var land in _lands.Values)
        {
            while (land is { IsToSave: true })
            {
                Update(land, moving: false);
                if (land.Work is { } work)
                    ((IAsyncResult)work.Task).AsyncWaitHandle.WaitOne();
            }

            land?.Work?.Cancel.Cancel();
        }

        _lands.Clear();
    }
}
