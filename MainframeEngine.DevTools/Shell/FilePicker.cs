using System.Globalization;
using MainframeEngine.UI.Rml;

namespace MainframeEngine.DevTools;

/// <summary>Chooses a file or a folder with a <see cref="FilePickerModel"/>. It asks before a file is replaced.</summary>
internal sealed class FilePicker : ToolDocument
{
    private static readonly RmlStructType<Row> s_row = new RmlStructType<Row>()
        .Member("name", static r => r.Entry.Name)
        .Member("css", static r => r.Css)
        .Member("mark", static r => r.Mark)
        .Member("size", static r => r.Size);

    private readonly List<Row> _rows = [];
    private RmlDataModel? _model;
    private Action<string>? _onAccept;
    private Action? _onCancel;
    private string _title = "";
    private string _accept = "";
    private string _path = "";
    private int _selected = -1;

    public FilePicker(ToolShell shell)
        : base(shell, ToolShell.Folder + "/file_picker.rml") => (Visible, View.Modal) = (false, true);

    /// <summary>What is being chosen; null while nothing is.</summary>
    public FilePickerModel? Model { get; private set; }

    private static string? Project => ContentPaths.ProjectDirectory;

    private sealed class Row(FileEntry entry)
    {
        public FileEntry Entry { get; } = entry;

        public bool Selected { get; set; }

        public string Css => "list-item" + (Entry.IsDirectory ? " dir" : "") + (Selected ? " selected" : "");

        public string Mark { get; } = RmlText.IconClasses(entry.IsDirectory ? "icon icon-folder icon-dir" : IconOf(entry.Name));

        public string Size { get; } = entry.IsDirectory ? "" : FormatSize(entry.Size);
    }

    private static string IconOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".mfsong" => "icon icon-music icon-audio",
        ".wav" or ".ogg" or ".mp3" or ".flac" => "icon icon-file-music icon-audio",
        _ => "file",
    };

    protected override void OnOpened() => _model = View.CreateDataModel("file_picker")
        .Bind("title", this, static d => d._title)
        .Bind("ok_label", this, static d => d._accept)
        .Bind("path", this, static d => d._path, static (d, value) => d._path = value ?? "")
        .Bind("file_name", this, static d => d.Model?.FileName ?? "", static (d, value) => d.Model?.FileName = value ?? "")
        .Bind("name_label", this, static d => d.Model?.Mode == FilePickerMode.Folder ? "Folder" : "File name")
        .Bind("error", this, static d => d.Model?.Error ?? "")
        .Bind("filter", this, static d => d.Model is { Filter.Count: > 0 } m ? string.Join(", ", m.Filter) : "")
        .Bind("has_project", this, static _ => Project is not null)
        .BindList("entries", _rows, s_row)
        .Event("up", Up)
        .Event("go", () => GoTo(_path))
        .Event("home", () => GoTo(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)))
        .Event("project", () => GoTo(Project ?? ""))
        .Event("assets", () => GoTo(Path.Combine(Project ?? "", ContentPaths.FolderName)))
        .Event("select", e => Select(e.GetArgument(0).GetInt32()))
        .Event("activate", e => Activate(e.GetArgument(0).GetInt32()))
        .Event("ok", Accept)
        .Event("cancel", Cancel);

    /// <summary>Asks for one.</summary>
    /// <param name="model">What for, and where to start.</param>
    /// <param name="title">Over the dialog.</param>
    /// <param name="accept">On the button.</param>
    /// <param name="onAccept">Gets the whole path.</param>
    /// <param name="onCancel">Nothing was chosen.</param>
    public void Show(FilePickerModel model, string title, string accept, Action<string> onAccept, Action? onCancel = null)
    {
        (Model, _title, _accept, _onAccept, _onCancel) = (model, title, accept, onAccept, onCancel);
        Visible = true;
        Refresh();
    }

    private void Refresh()
    {
        _rows.Clear();
        _selected = -1;
        if (Model is { } model)
        {
            _path = model.CurrentDirectory;
            foreach (var entry in model.Entries)
                _rows.Add(new Row(entry));
        }

        _model?.DirtyAll();
    }

    public void Up()
    {
        Model?.Up();
        Refresh();
    }

    public void GoTo(string folder)
    {
        Model?.Navigate(folder);
        Refresh();
    }

    /// <summary>A click: the name of a file goes into the field.</summary>
    public void Select(int index)
    {
        if (Model is null || (uint)index >= (uint)_rows.Count)
            return;
        if (_selected >= 0)
            _rows[_selected].Selected = false;
        _selected = index;
        _rows[index].Selected = true;
        Model.Select(_rows[index].Entry);
        _model?.DirtyAll();
    }

    /// <summary>A double click: opens a folder, or takes a file.</summary>
    public void Activate(int index)
    {
        if (Model is null || (uint)index >= (uint)_rows.Count)
            return;
        if (Model.Activate(_rows[index].Entry))
            Accept();
        else
            Refresh();
    }

    /// <summary>Takes what is in the field, unless there is something wrong with it.</summary>
    public void Accept()
    {
        if (Model is not { } model)
            return;
        if (!model.TryGetResult(out var path, out var exists))
        {
            _model?.Dirty("error");
            return;
        }

        if (model.Mode != FilePickerMode.Save || !exists)
        {
            Finish(path);
            return;
        }

        Shell.Message.Show(new MessageRequest
        {
            Title = "Replace file?",
            Message = $"{Path.GetFileName(path)} is there already.",
            Icon = "icon icon-alert-triangle icon-warn",
            Buttons = ["Replace", "Cancel"],
            DefaultButton = 1,
            CancelButton = 1,
            Callback = (button, _) =>
            {
                if (button == 0)
                    Finish(path);
            },
        });
    }

    private void Finish(string path)
    {
        var callback = _onAccept;
        Close();
        callback?.Invoke(path);
    }

    public void Cancel()
    {
        var callback = _onCancel;
        Close();
        callback?.Invoke();
    }

    private void Close()
    {
        HideAndReleaseFocus();
        (Model, _onAccept, _onCancel) = (null, null, null);
        Refresh();
    }

    protected override void OnLoaded(RmlDocument document) => Listen(document.AsElement(), "keydown", e =>
    {
        var key = (RmlKey)e.GetParameter("key_identifier", 0);
        if (key == RmlKey.Escape)
            Cancel();
        else if (key is RmlKey.Return or RmlKey.NumpadEnter && e.Target.Id == "path")
            GoTo(_path);
        else if (key is RmlKey.Return or RmlKey.NumpadEnter)
            Accept();
    }, inCapturePhase: true); // a text field keeps Enter to itself

    internal static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.#} MB"),
    };
}
