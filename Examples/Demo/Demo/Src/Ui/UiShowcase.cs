using System.Globalization;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Demo;

/// <summary>On the page of the widget gallery.</summary>
[Component]
public struct Showcase
{
    /// <summary>How many UI hot reloads the page has seen since the last reset.</summary>
    internal int Reloads;
}

/// <summary>Whether this build reloads UI files that change.</summary>
public readonly record struct HotReload(bool Enabled);

/// <summary>A UI file was saved, and the pages show it.</summary>
public readonly record struct UiReloaded;

/// <summary>Widget gallery with live values; counts UI hot reloads (edit showcase.rcss/.rml and save).</summary>
public static partial class UiShowcase
{
    private static readonly StringName s_reset = "reset", s_hot = "hot", s_reloads = "reloads", s_last = "last";

    public static void AddTo(SceneTree tree)
    {
        var world = tree.World;
        var ui = tree.Servers.Get<UiServer>();
        world.SetResource(new HotReload(ui?.HotReloadEnabled ?? false));
        if (ui is not null)
            ui.HotReloaded += (_, _) => world.SendEvent(new UiReloaded());
        AddSystems(tree.Schedules);
    }

    [System]
    private static void Show(Entity page, ref Showcase showcase, EventReader<UiReloaded> reloaded, EventReader<UiAction> actions, Res<HotReload> hot, ResMut<UiPages> pages)
    {
        var values = pages.Value[page];
        if (values.Get<string>("name") is null)
        {
            // What the controls start with. They write what the player changes.
            values.Set("name", "Ada");
            values.Set("volume", 0.7f);
            values.Set("quality", 2);
            values.Set("accent", "#2563eb");
            values.Set(s_last, "—");
        }

        foreach (ref readonly var _ in reloaded)
        {
            showcase.Reloads++;
            values.Set(s_last, DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
        }

        foreach (ref readonly var it in actions)
        {
            if (it.Page != page || it.Action != s_reset)
                continue;
            showcase.Reloads = 0;
            values.Set(s_last, "—");
        }

        values.Set(s_hot, hot.Value.Enabled);
        values.Set(s_reloads, showcase.Reloads);
    }
}
