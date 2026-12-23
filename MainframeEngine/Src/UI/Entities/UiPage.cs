using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Shows an RmlUi document over the game while the entity lives (docs/ui/ui-of-entities.md): what a <see cref="UiDocument"/> on a <see cref="UiLayer"/> is for a
/// node. Systems give it values to show through the world resource <see cref="UiPages"/>, and read what the player presses as <see cref="UiAction"/> events.
/// <c>default</c> does not work: start from a constructor.
/// </summary>
/// <param name="source">The document file, such as <c>Assets/UI/hud.rml</c>.</param>
[Component]
public struct UiPage(StringName source)
{
    /// <summary>The document file. Another one takes its place, with the same values.</summary>
    public StringName Source = source;

    /// <summary>Higher ones draw on top and get input first; of the same, the one that came later. Typical are 0 for a HUD, 10 for menus, 100 for what covers all.</summary>
    public int Layer;

    /// <summary>A hidden page is loaded, but costs nothing.</summary>
    public bool Visible = true;

    /// <summary>While it is visible, the pages below it and the game get no input.</summary>
    public bool Modal;

    /// <summary>When it is shown, the keyboard and the gamepad go to it. Off for a HUD that is only looked at.</summary>
    public bool AutoFocus = true;

    /// <summary>How large a <c>dp</c> is.</summary>
    public UiScaleMode ScaleMode;

    /// <summary>In dp: what the page is made for, with <see cref="UiScaleMode.ReferenceResolution"/>.</summary>
    public Vector2 ReferenceResolution = new(1920, 1080);

    /// <summary>A page without a document yet.</summary>
    public UiPage()
        : this(default)
    {
    }
}

/// <summary>
/// The player used an element of a <see cref="UiPage"/> that has an <c>action</c> attribute: pressed a button, changed a control or submitted a form
/// (docs/ui/ui-of-entities.md#actions).
/// </summary>
/// <param name="Page">The entity with the page.</param>
/// <param name="Action">The attribute.</param>
/// <param name="Value">Of a control, what it is now; of a form, the value of the button that submitted it; else the element's <c>value</c> attribute, or empty.</param>
public readonly record struct UiAction(Entity Page, StringName Action, string Value);
