using MainframeEngine.Tests.Saves;
using MainframeEngine.Tests.UI;

namespace MainframeEngine.Tests.Debugging;

[Collection(nameof(SerialRmlUi))]
public sealed class DevOverlayPanelsTests
{
    [Fact]
    public void BuiltInsAreTheTenPanelsInOrder()
    {
        using var ui = new UiTestTree();
        var overlay = new DevOverlay(ui.Tree);
        DevOverlayPanels.AddBuiltIns(overlay, engine: null);
        Assert.Equal(["frame", "profiler", "renderer", "shadows", "gpu", "textures", "audio", "physics", "network", "entities"], overlay.Panels.Select(p => p.Id));
    }

    [Fact]
    public void AGameOpensTheToolsThatTheBuildHas()
    {
        using var ui = new UiTestTree();
        var overlay = new DevOverlay(ui.Tree);
        Assert.False(overlay.HasEditMode);
        Assert.False(overlay.HasStudio);
        overlay.ToggleEditMode(); // nothing to open: nothing happens
        overlay.OpenStudio("Assets/Music/Theme.mfsong");

        var opened = new List<string?>();
        overlay.SetEditMode(() => opened.Add("edit mode"));
        overlay.SetStudio(opened.Add);
        Assert.True(overlay.HasEditMode);
        Assert.True(overlay.HasStudio);
        Assert.Equal(["edit-mode", "studio"], overlay.Panels.Select(p => p.Id));
        overlay.ToggleEditMode();
        overlay.OpenStudio("Assets/Music/Theme.mfsong");
        overlay.OpenStudio();
        Assert.Equal(["edit mode", "Assets/Music/Theme.mfsong", null], opened);
    }

    [Fact]
    public void PanelsWithoutTheirServerShowPlaceholdersAndDoNotThrow()
    {
        using var ui = new UiTestTree();
        var overlay = new DevOverlay(ui.Tree);
        ui.Servers.Register(overlay);
        DevOverlayPanels.AddBuiltIns(overlay, engine: null);
        var sink = new MemoryLogSink { Levels = Log.Level.Warning | Log.Level.Error };
        Log.AddSink(sink);
        try
        {
            overlay.Visible = true;
            for (var i = 0; i < 30; i++)
            {
                ui.Tick();
            }
        }
        finally
        {
            Log.RemoveSink(sink);
        }

        // No renderer/audio/physics/network servers registered: panels render "—" and RmlUi logs no warning or error.
        Assert.DoesNotContain(sink.Snapshot(), e => e.Category is "RmlUi" or "UI");
        var document = ui.Tree.Overlay<DevOverlayDocument>()!.View;
        foreach (var id in new[] { "frame", "profiler", "renderer", "shadows", "gpu", "textures", "audio", "physics", "network", "entities" })
            Assert.NotNull(document.QuerySelector($"[data-model=dev_{id}]"));
    }

    [Fact]
    public void FramePanelShowsTheAccumulatedFrameTimes()
    {
        using var ui = new UiTestTree();
        var overlay = new DevOverlay(ui.Tree);
        ui.Servers.Register(overlay);
        DevOverlayPanels.AddBuiltIns(overlay, engine: null);
        overlay.Visible = true;
        for (var i = 0; i < 30; i++)
        {
            ui.Tick();
        }

        var document = ui.Tree.Overlay<DevOverlayDocument>()!.View;
        var text = document.QuerySelector("[data-model=dev_frame]")!.InnerRml;
        Assert.Contains("60.0", text); // the tree ticks the overlay at 1/60 s
        Assert.Contains("16.67 / 16.67 / 16.67", text);
    }

    [Fact]
    public void FramePanelFullscreenBoxFollowsAndDrivesTheWindow()
    {
        using var ui = new UiTestTree();
        var window = new FakeWindow { Mode = WindowMode.ExclusiveFullscreen };
        ui.Tree.Window = window;
        var overlay = new DevOverlay(ui.Tree);
        ui.Servers.Register(overlay);
        DevOverlayPanels.AddBuiltIns(overlay, engine: null);
        overlay.Visible = true;
        ui.Tick(30);

        // A refresh shows the mode without writing it back: exclusive stays exclusive.
        var document = ui.Tree.Overlay<DevOverlayDocument>()!.View;
        var box = document.Document.AsElement().QuerySelectorAll("[data-model=dev_frame] input[type=checkbox]")[1];
        Assert.True(box.IsPseudoClassSet("checked"));
        Assert.Equal(WindowMode.ExclusiveFullscreen, window.Mode);

        box.Click();
        ui.Tick(30);
        Assert.Equal(WindowMode.Windowed, window.Mode);

        box.Click();
        ui.Tick(30);
        Assert.Equal(WindowMode.Fullscreen, window.Mode);
        Assert.True(box.IsPseudoClassSet("checked"));

        // Changed elsewhere (the settings menu): the box follows after the next refresh.
        window.Mode = WindowMode.Windowed;
        ui.Tick(30);
        Assert.False(box.IsPseudoClassSet("checked"));
    }

    [Fact]
    public void OverlayTreeCanBeRefreshedWithServersPresent()
    {
        using var ui = new UiTestTree();
        var overlay = new DevOverlay(ui.Tree);
        ui.Servers.Register(overlay);
        using var api = global::MainframeEngine.Networking.MultiplayerApi.Attach(ui.Tree);
        DevOverlayPanels.AddBuiltIns(overlay, engine: null);
        overlay.Visible = true;
        for (var i = 0; i < 20; i++)
        {
            ui.Tick();
        }

        var document = ui.Tree.Overlay<DevOverlayDocument>()!.View;
        // An idle MultiplayerApi: the network panel's body stays hidden.
        Assert.Contains("Offline", document.QuerySelector("[data-model=dev_network]")!.InnerRml);
    }

    [Fact]
    public void AudioPanelListsTheBusesAndWritesFadersBack()
    {
        using var ui = new UiTestTree();
        var overlay = new DevOverlay(ui.Tree);
        ui.Servers.Register(overlay);
        using var audio = Audio.AudioTestUtil.CreateServer(ui.Tree);
        DevOverlayPanels.AddBuiltIns(overlay, engine: null);
        overlay.Visible = true;
        ui.Tick(10);

        var document = ui.Tree.Overlay<DevOverlayDocument>()!.View;
        Assert.Equal(audio.Buses.Count, document.Document.AsElement().QuerySelectorAll(".dev-bus-name").Length);
        Assert.Contains(audio.DeviceName, document.QuerySelector("[data-model=dev_audio]")!.InnerRml, StringComparison.Ordinal);

        // A bus muted elsewhere shows up as a checked box after the next refresh.
        audio.Buses[1].Mute = true;
        ui.Tick(20);
        var boxes = document.Document.AsElement().QuerySelectorAll(".dev-bus input[type=checkbox]");
        Assert.True(boxes[2].IsPseudoClassSet("checked"));
        Assert.False(boxes[0].IsPseudoClassSet("checked"));
    }
}
