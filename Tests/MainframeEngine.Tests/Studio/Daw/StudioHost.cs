extern alias DevTools;

using DevTools::MainframeEngine.DevTools;
using MainframeEngine.Studio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Tests.UI;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Studio.Daw;

/// <summary>Studio over an empty game without a GPU or audio, with a project in a temporary folder.</summary>
internal sealed class StudioHost : IDisposable
{
    private readonly UiTestTree _ui = new(viewport: new(1600, 1000));
    private readonly TestLogSink _log = new();

    public StudioHost(bool isOpen = true)
    {
        Directory = System.IO.Directory.CreateTempSubdirectory("mf-studio").FullName;
        Log.AddSink(_log);
        Tree.Studio = Tool = new StudioTool(Tree, Directory, SettingsPath);
        if (!isOpen)
            return;
        Tool.Open();
        Tick(2);
    }

    /// <summary>The project's folder.</summary>
    public string Directory { get; }

    public string SettingsPath => Path.Combine(Directory, "studio.json");

    public SceneTree Tree => _ui.Tree;

    public StudioTool Tool { get; }

    public DawWindow Window => Tool.Window!;

    /// <summary>Warnings and errors of the documents.</summary>
    public IReadOnlyList<string> RmlMessages => _log.Messages;

    /// <summary>Makes a song in the project and opens it.</summary>
    public SongTab OpenNew(string name = "Theme")
    {
        Window.OpenSong(SongTab.CreateFile(SongPath(name)));
        Tick(3);
        return Window.Tab!;
    }

    public string SongPath(string name) => Path.Combine(Directory, "Assets", "Music", name + ".mfsong");

    /// <summary>As the engine does it: the tool, and then a frame of the game, which stands still.</summary>
    public void Tick(int frames = 1)
    {
        for (var i = 0; i < frames; i++)
        {
            Tree.OpenTool?.Update(1f / 60f);
            _ui.Tick();
        }
    }

    public void Send(InputEvent inputEvent) => Tree.OpenTool?.HandleInput(inputEvent);

    /// <summary>Presses a key while others are held, and lets go of all.</summary>
    public void Key(Key key, params Key[] held)
    {
        foreach (var other in held)
            Send(new InputEventKey { Key = other, Pressed = true });
        Send(new InputEventKey { Key = key, Pressed = true });
        Send(new InputEventKey { Key = key, Pressed = false });
        foreach (var other in held)
            Send(new InputEventKey { Key = other, Pressed = false });
        Tick();
    }

    public void Dispose()
    {
        Tool.Dispose();
        Log.RemoveSink(_log);
        _ui.Dispose();
        System.IO.Directory.Delete(Directory, recursive: true);
    }

    private sealed class TestLogSink : ILogSink
    {
        private readonly List<string> _messages = [];

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_messages)
                    return [.. _messages];
            }
        }

        public void Write(in LogEntry entry)
        {
            if (entry.Level < Log.Level.Warning || entry.Category is not ("RmlUi" or "UI"))
                return;
            lock (_messages)
                _messages.Add($"[{entry.Category}] {entry.Message}");
        }
    }
}

internal static class CanvasTest
{
    /// <summary>Has a canvas drawn, into its list.</summary>
    public static void Draw(ToolCanvas canvas)
    {
        canvas.QueueRedraw();
        canvas.EnsureDrawn();
    }
}

/// <summary>A song in a temporary folder, for what needs no window.</summary>
internal sealed class SongHost : IDisposable
{
    private SongTab? _tab;

    public string Directory { get; } = System.IO.Directory.CreateTempSubdirectory("mf-song").FullName;

    public SongTab Open(string path) => _tab = new SongTab(SongDocument.Load(path), new SongPlayer(null));

    public void Dispose()
    {
        _tab?.Dispose();
        System.IO.Directory.Delete(Directory, recursive: true);
    }
}
