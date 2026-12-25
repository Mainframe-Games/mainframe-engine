using System.Globalization;
using System.Text;
using MainframeEngine.UI.Rml;

namespace MainframeEngine.DevTools;

/// <summary>What a <see cref="MessageDialog"/> says or asks.</summary>
internal sealed record MessageRequest
{
    public string Title { get; init; } = "Message";

    /// <summary>Plain text, of one or more lines.</summary>
    public string Message { get; init; } = "";

    public IReadOnlyList<string> Buttons { get; init; } = ["OK"];

    /// <summary>The button that Enter presses.</summary>
    public int DefaultButton { get; init; }

    /// <summary>The button that Escape presses; the last one without.</summary>
    public int? CancelButton { get; init; }

    /// <summary>With a text field, which has this in it at first.</summary>
    public string? Input { get; init; }

    /// <summary>Gets the button, and what is in the text field.</summary>
    public Action<int, string>? Callback { get; init; }

    /// <summary>As <see cref="MenuItem.Icon"/>.</summary>
    public string Icon { get; init; } = "info-circle";

    /// <summary>Says that something did not work.</summary>
    public static MessageRequest Error(string message) => new() { Title = "Error", Message = message, Icon = "icon icon-alert-circle icon-error" };
}

/// <summary>A message or a question, over everything else until it is answered. Those that come meanwhile wait.</summary>
internal sealed class MessageDialog : ToolDocument
{
    private readonly Queue<MessageRequest> _waiting = new();

    public MessageDialog(ToolShell shell)
        : base(shell, ToolShell.Folder + "/message.rml") => (Visible, View.Modal) = (false, true);

    /// <summary>What is on the screen; null for nothing.</summary>
    public MessageRequest? Current { get; private set; }

    public void Show(MessageRequest request)
    {
        if (Current is not null)
        {
            _waiting.Enqueue(request);
            return;
        }

        Current = request;
        Visible = true;
        Fill();
    }

    private void Fill()
    {
        if (Current is not { } request || Document is not { IsNull: false } document)
            return;
        SetText("title-text", request.Title);
        document.GetElementById("title-icon").SetClassNames(RmlText.IconClasses(request.Icon));
        document.GetElementById("message").SetInnerRml(RmlText.Escape(request.Message).Replace("\n", "<br/>", StringComparison.Ordinal));

        var buttons = new StringBuilder();
        for (var i = 0; i < request.Buttons.Count; i++)
        {
            var css = i == request.DefaultButton ? " class=\"primary\"" : "";
            buttons.Append(CultureInfo.InvariantCulture, $"<button data-button=\"{i}\"{css}>{RmlText.Escape(request.Buttons[i])}</button>");
        }

        document.GetElementById("buttons").SetInnerRml(buttons.ToString());
        SetElementClass("input-row", "hidden", request.Input is null);
        if (request.Input is null)
            return;
        var input = document.GetElementById("input");
        input.SetValue(request.Input);
        input.Focus(focusVisible: true);
    }

    /// <summary>Answers it, as a click on a button does.</summary>
    public void Answer(int button)
    {
        if (Current is not { } request)
            return;
        var text = request.Input is null ? "" : View.FindLive("input") is { IsNull: false } input ? input.Value ?? "" : request.Input;
        Current = null;
        HideAndReleaseFocus();
        try
        {
            request.Callback?.Invoke(button, text);
        }
        finally
        {
            if (Current is null && _waiting.TryDequeue(out var next))
                Show(next);
        }
    }

    protected override void OnLoaded(RmlDocument document) => Listen(document.AsElement(), "keydown", e =>
    {
        if (Current is not { } request)
            return;
        var key = (RmlKey)e.GetParameter("key_identifier", 0);
        if (key is RmlKey.Return or RmlKey.NumpadEnter)
            Answer(request.DefaultButton);
        else if (key == RmlKey.Escape)
            Answer(request.CancelButton ?? (request.Buttons.Count - 1));
    }, inCapturePhase: true); // a text field keeps Enter to itself

    protected override void OnClick(RmlEvent e)
    {
        if (FindAttribute(e.Target, "data-button") is { } button)
            Answer(int.Parse(button, CultureInfo.InvariantCulture));
    }
}
