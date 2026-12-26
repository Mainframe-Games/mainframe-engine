using System.Globalization;
using System.Text;
using System.Text.Json;
using MainframeEngine.Ecs;

namespace MainframeEngine.DevTools;

/// <summary>
/// What was changed in edit mode and is in no file yet (docs/tools/edit-mode.md#keeping-changes): keeps some of it, by writing it to the scene and resource files of the project, and
/// reverts the rest.
/// </summary>
internal sealed class ChangeReview(SceneTree tree, EditHistory history)
{
    private int _seen = -1;
    private string? _project; // known while the game runs; when it ends, hot reload ends before edit mode

    public List<PendingChange> Rows { get; private set; } = [];

    /// <summary>Is told which files of the game have something new.</summary>
    public Action<IEnumerable<string>>? Written { get; init; }

    /// <summary>The list is shown.</summary>
    public bool IsOpen { get; set; }

    /// <summary>What came of the last time, or why nothing did.</summary>
    public string Message { get; private set; } = "";

    /// <summary>Goes up when there is something else to show.</summary>
    public int Version { get; private set; }

    /// <summary>Finds out what is different by now, when something was done since.</summary>
    public void Update()
    {
        if (_seen == history.Version)
            return;
        _seen = history.Version;
        _project = AssetHotReload.Of(tree)?.ProjectFolder ?? _project;
        var left = Rows.Where(static row => !row.IsKept).Select(static row => (row.Owner, row.What)).ToHashSet();
        Rows = PendingChange.Of(history);
        foreach (var row in Rows)
            row.IsKept = !left.Contains((row.Owner, row.What));
        if (Rows.Count > 0)
            Message = "";
        Version++;
    }

    public void Toggle(int index)
    {
        if ((uint)index >= (uint)Rows.Count)
            return;
        Rows[index].IsKept = !Rows[index].IsKept;
        Version++;
    }

    public IReadOnlyDictionary<Entity, string> KeepAll()
    {
        Update();
        foreach (var row in Rows)
            row.IsKept = true;
        return Finish();
    }

    public IReadOnlyDictionary<Entity, string> RevertAll()
    {
        Update();
        foreach (var row in Rows)
            row.IsKept = false;
        return Finish();
    }

    /// <summary>Writes the rows that are chosen, and reverts the others. When a file cannot be written, nothing happens but that <see cref="Message"/> says so.</summary>
    /// <returns>Entities that were pasted, with what the scene file calls them now.</returns>
    public IReadOnlyDictionary<Entity, string> Finish()
    {
        Update();
        Version++;
        var names = new Dictionary<Entity, string>();
        var kept = Rows.FindAll(static row => row.IsKept);
        var reload = AssetHotReload.Of(tree);
        var written = new List<(string Path, string Source, int Count)>();
        var pasted = new List<PendingPaste>();
        var refused = new List<(PendingChange Row, string Reason)>();
        string? edits = null;
        try
        {
            var files = new List<(string Path, string Source, FileBuild Build)>();
            foreach (var group in kept.GroupBy(FileOf))
            {
                if (group.Key is not { } path)
                    refused.AddRange(group.Select(static row => (row, row is PendingProperty ? "it is on a resource that is from a model, or made in code" : "the entity is not from the file of the scene")));
                else if (reload?.SourceOf(path) is not { } source)
                    refused.AddRange(group.Select(static row => (row, "the game does not know where the source of its files is")));
                else
                    files.Add((path, source, Build(path, source, [.. group], refused)));
            }

            if (refused.Count > 0)
                edits = WriteEdits(refused);
            foreach (var (path, source, build) in files)
            {
                if (build.Rows.Count == 0)
                    continue;
                DurableFile.Write(source, build.Bytes);
                written.Add((path, source, build.Rows.Count));
                pasted.AddRange(build.Rows.OfType<PendingPaste>());
                foreach (var (entity, name) in build.Names)
                    names[entity] = name;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            Message = $"Nothing was kept or reverted: {e.Message}";
            Log.Warning($"[Edit] {Message}");
            return new Dictionary<Entity, string>();
        }

        var reverted = Rows.Count - kept.Count;
        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (!Rows[i].IsKept)
                Rows[i].Revert();
        }

        foreach (var paste in pasted)
            paste.Despawn(); // the file has it now, and brings its own
        history.Clear();
        if (written.Count > 0)
        {
            foreach (var result in reload!.Reload(written.Select(static file => file.Source)))
            {
                if (result.Failed)
                    Log.Warning($"[Edit] {result.Path} was written, but the running game could not read it: {result.Effect}");
            }
        }

        Written?.Invoke(written.Select(static file => file.Path));
        Update();
        Message = Describe(written, refused.Count, edits, reverted);
        if (Message.Length > 0)
            Log.Info($"[Edit] {Message}");
        return names;
    }

    /// <summary>When the game ends with changes that nobody looked at: puts all of them on the list, so that they are not lost.</summary>
    /// <returns>Where it is; null when there were none.</returns>
    public string? Rescue()
    {
        Update();
        if (Rows.Count == 0)
            return null;
        try
        {
            var path = WriteEdits([.. Rows.Select(static row => (row, "the game was closed before it was kept or reverted"))]);
            Log.Warning($"[Edit] {Count(Rows.Count)} of edit mode {(Rows.Count == 1 ? "was" : "were")} not kept or reverted. The list is in {path}.");
            return path;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"[Edit] {Count(Rows.Count)} of edit mode {(Rows.Count == 1 ? "is" : "are")} lost: {e.Message}");
            return null;
        }
    }

    public static string Count(int changes) => changes == 1 ? "1 change" : $"{changes} changes";

    private static string Describe(List<(string Path, string Source, int Count)> written, int refused, string? edits, int reverted)
    {
        var text = new StringBuilder();
        foreach (var (path, _, count) in written)
            text.Append(CultureInfo.InvariantCulture, $"{Count(count)} written to {path}. ");
        if (edits is not null)
            text.Append(CultureInfo.InvariantCulture, $"{Count(refused)} that no file can hold {(refused == 1 ? "is" : "are")} listed in {edits}, and on the clipboard. ");
        if (reverted > 0)
            text.Append(CultureInfo.InvariantCulture, $"{Count(reverted)} reverted.");
        return text.ToString().TrimEnd();
    }

    private static string? FileOf(PendingChange row) => row switch
    {
        PendingProperty it => ResourceFiles.Find(it.Slot.Resource)?.File,
        PendingPaste it => it.Level,
        _ => row.Where?.Scene,
    };

    // ── Files ──────────────────────────────────────────────────────────────────

    private sealed record FileBuild(byte[] Bytes, List<PendingChange> Rows, IReadOnlyDictionary<Entity, string> Names);

    // All at once. If the game could not read that, one after the other, to find out which of them it is.
    private FileBuild Build(string path, string source, List<PendingChange> rows, List<(PendingChange Row, string Reason)> refused)
    {
        rows = [.. rows.OrderBy(static row => row switch { PendingDeletion => 2, PendingPaste => 1, _ => 0 })]; // a copy may be of what is deleted
        var cannot = new List<(PendingChange Row, string Reason)>();
        var build = Try(path, source, rows, cannot, out var error);
        if (error is not null)
        {
            cannot.Clear();
            var good = new List<PendingChange>();
            foreach (var row in rows)
            {
                var before = cannot.Count;
                var next = Try(path, source, [.. good, row], cannot, out error);
                if (error is not null)
                    cannot.Add((row, error));
                if (cannot.Count == before)
                    (build, good) = (next, [.. good, row]);
            }

            build = build with { Rows = good };
        }

        refused.AddRange(cannot);
        return build;
    }

    private FileBuild Try(string path, string source, List<PendingChange> rows, List<(PendingChange Row, string Reason)> cannot, out string? error)
    {
        using var file = EditedFile.Read(path, source, tree.WorldOrNull);
        var done = new List<PendingChange>();
        foreach (var row in rows)
        {
            try
            {
                file.Apply(row);
                done.Add(row);
            }
            catch (CannotSayException e)
            {
                cannot.Add((row, e.Message));
            }
        }

        var bytes = file.ToBytes();
        error = null;
        if (done.Count > 0 && FileExtensions.Matches(path, FileExtensions.Scene))
        {
            try
            {
                EntityScene.Parse(bytes, path).Dependencies?.ReleaseExternal();
            }
            catch (Exception e) when (e is InvalidDataException or InvalidOperationException or KeyNotFoundException or JsonException or ArgumentException or NotSupportedException or FormatException or IOException)
            {
                error = $"the file could not be read with it: {e.Message}";
            }
        }

        return new FileBuild(bytes, done, file.Pasted);
    }

    private string WriteEdits(IEnumerable<(PendingChange Row, string Reason)> rows)
    {
        var scene = tree.CurrentScenePath;
        using var file = new EditsFile(scene, tree.WorldOrNull);
        foreach (var (row, reason) in rows)
            file.Add(row, reason);
        var bytes = file.ToBytes();
        var project = _project ?? AppContext.BaseDirectory;
        var name = $"{Path.GetFileNameWithoutExtension(scene) ?? "game"}-{DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";
        var path = Path.Combine(project, "edits", name + FileExtensions.Edits);
        for (var i = 2; File.Exists(path); i++)
            path = Path.Combine(project, "edits", $"{name}-{i}{FileExtensions.Edits}");
        DurableFile.Write(path, bytes);
        tree.Servers.Get<UiServer>()?.ClipboardText = Encoding.UTF8.GetString(bytes);
        return path;
    }
}
