using System.Globalization;
using Silk.NET.Input;

namespace MainframeEngine.Studio.Daw;

// What buttons, menus and keys stand for.
internal sealed partial class DawWindow
{
    private const string RecentCommand = "song.recent:";

    public override void Execute(string command) => Guard("That did not work", () => Run(command));

    private void Run(string command)
    {
        switch (command)
        {
            case "file.menu" or "edit.menu" or "view.menu" or "song.menu": ShowMenu(command[..^5]); return;
            case "file.new_song": NewSong(); return;
            case "file.new_impact": NewSound("Impact", ImpactSound.Of(ImpactMaterial.Wood)); return;
            case "file.new_granular": NewSound("Texture", new GranularSound { Layers = [new GranularLayer()] }); return;
            case "file.open": ChooseFile(); return;
            case "file.close": WantsToClose = true; return;
            case "music.browser": ToggleRightTab(adaptive: false); return;
            case "music.adaptive": ToggleRightTab(adaptive: true); return;
            case "music.midi": MidiMenu(); return;
            case "music.plugins": PluginsMenu(); return;
            case var _ when command.StartsWith(RecentCommand, StringComparison.Ordinal):
                OpenRecent(int.Parse(command.AsSpan(RecentCommand.Length), NumberStyles.None, CultureInfo.InvariantCulture));
                return;
        }

        if (!RunOnSound(command) && Tab is { } song)
            RunOnSong(song, command);
    }

    private void RunOnSong(SongTab song, string command)
    {
        var history = song.Document.History;
        switch (command)
        {
            case "file.save": Save(); break;
            case "file.save_as": SaveAs(); break;
            case "file.take": TakeTheirs(song); break;
            case "file.keep": KeepMine(song); break;
            case "file.compare": CompareWithTheirs(song); break;
            case "edit.undo": history.Undo(); break;
            case "edit.redo": history.Redo(); break;
            case "edit.delete": song.Controller.Delete(); break;
            case "edit.duplicate": song.Controller.Duplicate(); break;
            case "song.play": song.Player.TogglePlay(); break;
            case "song.adaptive_play": song.PlayAdaptive(fromPlayhead: false); break;
            case "song.adaptive_play_here": song.PlayAdaptive(fromPlayhead: true); break;
            case "song.fire_stinger": song.FireStinger(); break;
            case "song.make_adaptive" when !song.Document.IsReadOnly && song.Document.Song.Adaptive is null:
                song.Document.EnableAdaptive();
                ShowRightTab(adaptive: true);
                break;
            case "song.stop": song.Player.Stop(); break;
            case "song.rewind": song.Controller.Key(Key.Home, ToolModifiers.None); break;
            case "song.loop": song.Controller.ToggleLoop(); break;
            case "song.record": song.Controller.ToggleRecording(); break;
            case "song.render": SongView.Render(song); break;
            case "song.bake": SongView.Bake(song); break;
            case "song.render_menu":
                Popup.Show(
                [
                    new MenuItem(BakeLabel, "song.bake", "Ctrl+B", song.Document.Song.Adaptive is not null, Icon: "package"),
                    new MenuItem("Render Timeline…", "song.render", "Ctrl+E", Icon: "download"),
                ], Bar.Below("song-render").X, Bar.Below("song-render").Y, Execute);
                break;
            case "song.piano_roll": TogglePane(SongBottomPanel.PianoRoll); break;
            case "song.mixer": TogglePane(SongBottomPanel.Mixer); break;
            case "song.curves": TogglePane(SongBottomPanel.Curves); break;
            case "song.hide_pane": SetPane(SongBottomPanel.None); break;
            case "song.mute_track" when song is { SelectedTrack: { } track, Document.IsReadOnly: false }: song.Document.SetTrackMute(track, !track.Mute); break;
            case "song.solo_track" when song is { SelectedTrack: { } track, Document.IsReadOnly: false }: song.Document.SetTrackSolo(track, !track.Solo); break;
            case "song.signature": SongPanel.SignatureMenu(Bar.Below("song-sig")); break;
            case "song.snap": SongPanel.SnapMenu(Bar.Below("song-snap")); break;
            case "song.quantize": SongPanel.QuantizeMenu(Bar.Below("song-quantize")); break;
            case "song.add_instrument_track": SongPanel.AddTrack(SongTrackKind.Instrument); break;
            case "song.add_audio_track": SongPanel.AddTrack(SongTrackKind.Audio); break;
            case "song.copy_notes": song.Controller.CopyNotes(); break;
            case "song.paste_notes": song.Controller.PasteNotes(); break;
            case "song.quantize_notes": song.Controller.Quantize(); break;
        }
    }

    // ── Keys ───────────────────────────────────────────────────────────────────

    private void Press(Key key)
    {
        var modifiers = Modifiers;
        if (CommandOf(key, modifiers) is { } command)
        {
            Execute(command);
            return;
        }

        if (Sound is not null)
        {
            if (modifiers == ToolModifiers.None && key is Key.Space or Key.Delete or Key.Backspace or Key.Escape)
                Execute(key switch { Key.Space => "sound.play", Key.Escape => "sound.close", _ => "sound.delete" });
            return;
        }

        var handled = false;
        if (Tab is { } tab)
            Guard("Song edit failed", () => handled = tab.Controller.Key(key, modifiers));
        if (handled || key != Key.Escape)
            return;
        if (SynthWindow.IsOpen || PluginWindow.IsOpen)
        {
            PluginWindow.Close();
            SynthWindow.Close();
        }
        else
        {
            WantsToClose = true;
        }
    }

    /// <summary>What a key stands for that is not one of the song's own; null for none. Ctrl is Cmd too.</summary>
    internal static string? CommandOf(Key key, ToolModifiers modifiers)
    {
        if ((modifiers & ToolModifiers.Command) != 0)
        {
            var shift = (modifiers & ToolModifiers.Shift) != 0;
            return key switch
            {
                Key.N => "file.new_song",
                Key.O => "file.open",
                Key.S => shift ? "file.save_as" : "file.save",
                Key.W => "file.close",
                Key.Z => shift ? "edit.redo" : "edit.undo",
                Key.Y => "edit.redo",
                Key.E => "song.render",
                Key.B => "song.bake",
                _ => null,
            };
        }

        return modifiers != ToolModifiers.None ? null : key switch
        {
            Key.P => "song.piano_roll",
            Key.X => "song.mixer",
            Key.F => "music.browser",
            Key.A => "music.adaptive",
            Key.T => "song.fire_stinger",
            Key.M => "song.mute_track",
            Key.S => "song.solo_track",
            _ => null,
        };
    }

    // ── Menus ──────────────────────────────────────────────────────────────────

    private void ShowMenu(string menu)
    {
        var (x, y) = Bar.Below("menu-" + menu);
        Popup.Show(MenuItems(menu), x, y, Execute);
    }

    // Or how far it is; choosing it stops it then.
    private string BakeLabel => SongView.BakeJob is { } job ? string.Create(CultureInfo.InvariantCulture, $"Cancel Bake ({job.Progress * 100:0} %)") : "Bake Adaptive Music";

    /// <summary>The items of the bar's file, edit, view or song menu.</summary>
    internal List<MenuItem> MenuItems(string menu)
    {
        var song = Sound is null ? Tab : null;
        var isOpen = song is not null;
        var editable = song is { Document.IsReadOnly: false };
        var adaptive = song?.Document.Song.Adaptive is not null;
        var history = Sound?.History ?? song?.Document.History;
        var notes = song is { Focus: SongArea.PianoRoll };
        return menu switch
        {
            "file" =>
            [
                new MenuItem("New Song…", "file.new_song", "Ctrl+N", Icon: "music"),
                new MenuItem("New Impact Sound…", "file.new_impact", Icon: "bolt"),
                new MenuItem("New Granular Sound…", "file.new_granular", Icon: "wave-sine"),
                new MenuItem("Open…", "file.open", "Ctrl+O", Icon: "folder-open"),
                .. RecentItems(),
                MenuItem.Separator,
                new MenuItem("Save", "file.save", "Ctrl+S", isOpen || Sound is not null, Icon: "device-floppy"),
                new MenuItem("Save As…", "file.save_as", "Ctrl+Shift+S", isOpen, Icon: "file-export"),
                MenuItem.Separator,
                new MenuItem("Render…", "song.render", "Ctrl+E", isOpen, Icon: "download"),
                new MenuItem(BakeLabel, "song.bake", "Ctrl+B", adaptive, Icon: "package"),
                MenuItem.Separator,
                new MenuItem("Close Studio", "file.close", "Ctrl+W", Icon: "x"),
            ],
            "edit" =>
            [
                new MenuItem(history?.UndoAction is { } undo ? $"Undo {undo.Name}" : "Undo", "edit.undo", "Ctrl+Z", history?.CanUndo == true, Icon: "arrow-back-up"),
                new MenuItem(history?.RedoAction is { } redo ? $"Redo {redo.Name}" : "Redo", "edit.redo", "Ctrl+Shift+Z", history?.CanRedo == true, Icon: "arrow-forward-up"),
                MenuItem.Separator,
                new MenuItem("Copy Notes", "song.copy_notes", "Ctrl+C", notes && song!.SelectedNotes.Count > 0, Icon: "copy"),
                new MenuItem("Paste Notes", "song.paste_notes", "Ctrl+V", notes && editable, Icon: "clipboard"),
                new MenuItem("Duplicate", "edit.duplicate", "Ctrl+D", editable && song!.SelectedClip is not null, Icon: "copy"),
                new MenuItem("Delete", "edit.delete", "Del", editable && song!.SelectedClip is not null, Icon: "trash"),
                new MenuItem("Quantize Notes", "song.quantize_notes", "Q", notes && editable, Icon: "magnet"),
            ],
            "view" =>
            [
                new MenuItem("Piano Roll", "song.piano_roll", "P", isOpen, Css: Current(song?.Panel == SongBottomPanel.PianoRoll), Icon: "piano"),
                new MenuItem("Mixer", "song.mixer", "X", isOpen, Css: Current(song?.Panel == SongBottomPanel.Mixer), Icon: "adjustments-alt"),
                new MenuItem("Curves", "song.curves", null, adaptive, Css: Current(song?.Panel == SongBottomPanel.Curves), Icon: "wave-sine"),
                new MenuItem("Hide Pane", "song.hide_pane", null, isOpen && song!.Panel != SongBottomPanel.None, Icon: "layout-bottombar"),
                MenuItem.Separator,
                new MenuItem("Browser", "music.browser", "F", Css: Current(Settings is { ShowBrowser: true, AdaptiveTab: false }), Icon: "layout-sidebar-right"),
                new MenuItem("Adaptive", "music.adaptive", "A", Css: Current(Settings is { ShowBrowser: true, AdaptiveTab: true }), Icon: "stack-2"),
            ],
            _ =>
            [
                new MenuItem(song?.Player.IsPlaying == true ? "Stop" : "Play", "song.play", "Space", isOpen, Icon: song?.Player.IsPlaying == true ? "player-stop" : "player-play"),
                new MenuItem("To Start", "song.rewind", "Home", isOpen, Icon: "home"),
                new MenuItem(song?.Document.Song.Loop.Enabled == true ? "Loop Off" : "Loop", "song.loop", "L", isOpen, Icon: "repeat"),
                new MenuItem(song?.Midi.IsRecording == true ? "Stop Recording" : "Record", "song.record", "R", isOpen, Icon: "point-filled"),
                new MenuItem("MIDI Keyboards…", "music.midi", Icon: "keyboard"),
                new MenuItem("VST3 Plugins…", "music.plugins", Icon: "plug"),
                MenuItem.Separator,
                new MenuItem("Make Adaptive", "song.make_adaptive", null, editable && !adaptive, Icon: "stack-2"),
                new MenuItem(song?.IsPlayingAdaptive == true ? "Stop Adaptive" : "Play Adaptive", "song.adaptive_play", "Shift+Space", adaptive, Icon: "player-track-next"),
                new MenuItem("Play Adaptive from Here", "song.adaptive_play_here", "Alt+Shift+Space", adaptive, Icon: "player-track-next"),
                new MenuItem("Fire Stinger", "song.fire_stinger", "T", song?.IsPlayingAdaptive == true, Icon: "bolt"),
                MenuItem.Separator,
                new MenuItem("Add Instrument Track", "song.add_instrument_track", null, editable, Icon: "music"),
                new MenuItem("Add Audio Track", "song.add_audio_track", null, editable, Icon: "file-music"),
                MenuItem.Separator,
                new MenuItem(song?.SelectedTrack?.Mute == true ? "Unmute Track" : "Mute Track", "song.mute_track", "M", editable && song!.SelectedTrack is not null, Icon: "volume-off"),
                new MenuItem(song?.SelectedTrack?.Solo == true ? "Unsolo Track" : "Solo Track", "song.solo_track", "S", editable && song!.SelectedTrack is not null, Icon: "ear"),
            ],
        };
    }

    private static string? Current(bool isCurrent) => isCurrent ? "current" : null;

    // Which keyboards are listened to. They are known by name, as their numbers change when they are plugged in anew.
    private void MidiMenu()
    {
        Midi.Refresh();
        List<MenuItem> items = [MenuItem.Header("MIDI keyboards")];
        foreach (var device in Midi.Devices)
            items.Add(new MenuItem(device.Online ? device.Name : device.Name + " (unplugged)", "midi:" + device.Name, Css: Current(device.Enabled), Icon: "keyboard"));
        if (Midi.Devices.Count == 0)
            items.Add(new MenuItem(Midi.Error ?? "None is plugged in", null, Enabled: false, Icon: "keyboard"));
        var (x, y) = Bar.Below("menu-song");
        Popup.Show(items, x, y, command =>
        {
            var name = command["midi:".Length..];
            var inputs = Settings.MidiInputs;
            Settings = Settings with { MidiInputs = inputs.Contains(name) ? [.. inputs.Where(input => input != name)] : [.. inputs, name] };
            Midi.SetEnabled(Settings.MidiInputs);
            SaveSettings();
        });
    }
}
