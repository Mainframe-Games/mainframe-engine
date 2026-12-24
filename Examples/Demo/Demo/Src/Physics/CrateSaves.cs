using System.Globalization;
using MainframeEngine;
using MainframeEngine.Ecs;
using MainframeEngine.Localization;
using MainframeEngine.UI.Rml;

namespace Demo;

/// <summary>
/// The save games of Physics 3D, a world resource: three slots that save and load the crates through the engine's <see cref="SaveServer"/>, with thumbnails, a description and the
/// play time. The panel's rows, its message and the selected slot are values of the page.
/// </summary>
public sealed partial class CrateSaves
{
    /// <summary>The names of the slots.</summary>
    public static readonly string[] SlotNames = ["physics-1", "physics-2", "physics-3"];

    private const string EmptyThumb = "/Assets/icon.png";

    private static readonly StringName s_slots = "slots", s_selected = "selected", s_status = "status", s_select = "select", s_save = "save", s_load = "load";

    private static readonly RmlStructType<Slot> s_row = new RmlStructType<Slot>()
        .Member("index", static s => s.Index)
        .Member("title", static s => s.Title)
        .Member("detail", static s => s.Detail)
        .Member("thumb", static s => s.Thumb)
        .Member("filled", static s => s.Filled)
        .Member("selected", static s => s.Selected);

    private Task<SaveResult>? _saving;
    private string? _locale;

    private sealed record Slot(int Index, string Title, string Detail, string Thumb, bool Filled, bool Selected);

    public static void AddTo(SceneTree tree)
    {
        tree.World.SetResource(new CrateSaves());
        AddSystems(tree.Schedules);
    }

    /// <summary>Saves the crates into the selected slot: they are written down now, and to the disk by a worker.</summary>
    public Task<SaveResult> Save(World world)
    {
        var values = ValuesOf(world);
        var slot = SlotNames[values.Get(s_selected, 0)];
        if (world.Resource<ServerRegistry>().Get<SaveServer>() is not { } saves)
            return Task.FromResult(new SaveResult(slot, SaveStatus.IoError, "No save server.", null));
        var snapshot = Physics3D.Snapshot(world, Physics3D.PileOf(world));
        var description = Tr.N("{0} crate", "{0} crates", snapshot.Crates.Count);
        values.Set(s_status, Tr._("Saving…"));
        return _saving = saves.SaveAsync(slot, snapshot, CrateSave.Schema, new SaveInfo(description, Thumbnail: GameHost.Project?.Saves.Thumbnails ?? false));
    }

    /// <summary>Has the crates of the selected slot in place of those that are there.</summary>
    public LoadStatus Load(World world)
    {
        if (world.Resource<ServerRegistry>().Get<SaveServer>() is not { } saves)
            return LoadStatus.IoError;
        var values = ValuesOf(world);
        var result = saves.Load(SlotNames[values.Get(s_selected, 0)], CrateSave.Schema);
        if (result.Data is { } save)
            Physics3D.Restore(world, Physics3D.PileOf(world), save);
        values.Set(s_status, result.Status switch
        {
            LoadStatus.Ok => Tr._("Loaded."),
            LoadStatus.RecoveredFromBackup => Tr._("The save was damaged: restored the copy from {0}.", Time(result.Info?.SavedUtc)),
            LoadStatus.NotFound => Tr._("This slot is empty."),
            LoadStatus.TooNew => Tr._("This save comes from a newer version of the game."),
            _ => Tr._("The save could not be loaded."),
        });
        Fill(values, saves);
        return result.Status;
    }

    [System]
    [After(typeof(Physics3D), "Tend")]
    private static void Run(World world, EventReader<UiAction> actions, ResMut<CrateSaves> slots, ResMut<ServerRegistry> servers, ResMut<UiPages> pages, Res<SceneEntities> scene)
    {
        if (Physics3D.PileOf(world).IsNull)
            return;
        var (self, panel) = (slots.Value, scene.Value["panel"]);
        var values = pages.Value[panel];
        var old = values.List(s_slots, s_row).Count == 0 || self._locale != Tr.CurrentLocale;
        self._locale = Tr.CurrentLocale;
        values.Get(s_status, "");
        foreach (ref readonly var it in actions)
        {
            if (it.Action == s_select && int.TryParse(it.Value, CultureInfo.InvariantCulture, out var slot))
            {
                values.Set(s_selected, Math.Clamp(slot, 0, SlotNames.Length - 1));
                old = true;
            }
            else if (it.Action == s_save)
                _ = self.Save(world);
            else if (it.Action == s_load)
                self.Load(world);
        }

        if (self._saving is { IsCompleted: true } saved)
        {
            self._saving = null;
            values.Set(s_status, saved.Result.Status == SaveStatus.Ok ? Tr._("Saved.") : Tr._("The game could not be saved."));
            // The picture has the name of the one before, which the UI still has in memory.
            if (pages.Value.ViewOf(panel) is { } view)
                servers.Value.Get<UiServer>()?.Reload(view, UiReloadKind.Textures);
            old = true;
        }

        if (old)
            Fill(values, servers.Value.Get<SaveServer>());
    }

    private static UiValues ValuesOf(World world) => world.Resource<UiPages>()[world.Resource<SceneEntities>()["panel"]];

    private static void Fill(UiValues values, SaveServer? saves)
    {
        var infos = saves?.ListSlots() ?? [];
        var selected = values.Get(s_selected, 0);
        var rows = values.List(s_slots, s_row);
        rows.Clear();
        for (var i = 0; i < SlotNames.Length; i++)
        {
            var name = SlotNames[i];
            var info = infos.FirstOrDefault(it => it.Slot == name);
            var detail = info is null ? Tr._("Empty") : info.IsReadable ? $"{info.Description} · {PlayTime(info.PlayTime)} · {Time(info.SavedUtc)}" : Tr._("Unreadable");
            var thumb = info?.ThumbnailPath is { } path && File.Exists(path) ? path : EmptyThumb;
            rows.Add(new Slot(i, Tr._("Slot {0}", i + 1), detail, thumb, info is { IsReadable: true }, i == selected));
        }

        values.Changed(s_slots);
    }

    private static string PlayTime(TimeSpan time) => time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.InvariantCulture);

    private static string Time(DateTimeOffset? utc) => utc is { } t ? t.ToLocalTime().ToString("t", Tr.Culture) : "";
}
