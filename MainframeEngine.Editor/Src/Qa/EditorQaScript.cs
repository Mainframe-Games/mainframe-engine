using System.Globalization;
using System.Numerics;
using Silk.NET.Input;

namespace MainframeEngine.Editor;

/// <summary>
/// <c>--qa-script &lt;file&gt; --qa-out &lt;dir&gt;</c>: drives the real editor with input pushed through the scene tree's input
/// path (UI first, then the editor's nodes — the same routing as SDL input) and captures frames, for QA where
/// computer-use cannot target the unbundled process. One command per line (<c>#</c> comments):
/// <code>
/// wait 30                     # frames, not seconds (the editor runs at the display rate, often 120 fps)
/// click 120 40 [right|middle] # layout points (the editor UI's dp), or: click #element-id (any editor document)
/// drag 600 400 700 420 [left|right|middle] [frames]
/// move 600 400
/// wheel 1                     # over the last mouse position
/// key W [cmd] [shift] [alt]   # press and release (Silk key names)
/// hold W / release W
/// type Box2                   # text into the focused field
/// command file.save           # any EditorCommands id
/// open path/to/scene.mfscene   # or a document.rml: opens a UI preview tab; a .mftimeline opens a timeline tab in video
///                             # mode, a video (.mp4 .mov .mkv .webm) shows in its Source viewer
/// mode game|video             # switches the editor mode
/// video set whisper-model tiny.en   # a Video setting (whisper-model, ffmpeg) for this run (QA runs save no settings)
/// video import path/to/clip.mp4     # copies an outside file into Assets/Video/Media (wait-for video-jobs)
/// video source Assets/Video/Media/clip.mp4   # shows a project file in the Source viewer (wait-for video-jobs)
/// video seek 4.5              # moves the active timeline's playhead
/// video select V1 2.0         # selects the clip on that track at that time (and its linked partners)
/// video timeline Vertical name # a new timeline (Vertical, Landscape or Square) in Assets/Video/Timelines, opened
/// video fit 1 [scale%]        # the selected video clip's Fit (0 fit, 1 fill, 2 stretch) and scale
/// video export vertical-30    # opens Export Video on that preset (then accept, wait-for video-jobs)
/// video reset                 # deletes the project's Assets/Video and Exports (QA runs on the Demo)
/// menu 2                      # choose item 2 of the open popup menu (or: menu edit.undo)
/// pick Floor                  # tree or list picker: select the row with this label
/// search omni                 # tree or list picker: type into the search field
/// favorite OmniLight3D        # tree picker: star or un-star the row with this label
/// accept / cancel             # the open dialog's OK / Cancel
/// capture name                # saves &lt;out&gt;/name.png
/// log text                    # writes to the output
/// wait-for project|idle|playing|stopped [seconds]   # until a project and scene are open / no build runs / a game runs
/// wait-for video-jobs [seconds]                      # until video mode runs no probe, import or export job
/// wait-for video-position 9.5 [seconds]              # until the active timeline's playhead is at or past 9.5 s
/// file-drag Assets/x.mfscene #element-id   # drags a project file from the FileSystem panel onto an element
/// edit-file path text…        # appends a line to a project file (QA of code reload)
/// replace-in-file path old new   # edits a project file in place
/// timing label                # logs the seconds since the previous timing mark
/// set #element-id text…       # sets a field's value (unbound fields; data-bound ones: use the dialog's own step)
/// new-project folder name     # fills the New Project wizard's location and name
/// add-node Type [Name]        # adds a node under the selection (or the root) of the active scene
/// play-args args…             # Play (F5) with extra game arguments, e.g. --screenshot out.png
/// recent-project folder name [hours]   # lists a project in the Project Manager, opened hours ago (creates its project.mfproj)
/// open-project folder         # opens a project like the Project Manager does
/// camera x y z distance yaw pitch      # the active scene's editor camera: orbit pivot, distance, degrees
/// collapse Node/Path / expand Node/Path  # a scene tree row
/// update-preview X.Y.Z       # the update dialog for a made-up release (no network)
/// view-resolution full        # the 3D view's resolution for this run (auto, full, threeQuarters, half; not saved)
/// select-add Node/Path        # adds a node to the selection (it becomes the active one)
/// pivot median|active|individual       # the multi-node gizmo's pivot (G7.1)
/// res-menu Property [res-save|res-unique|res-unique-deep|res-open|res-show]   # a resource row's More menu (G7.2)
/// handle-drag 0 dx dy [frames]          # drags range handle 0 of the selection by (dx, dy) points (G7.3)
/// box-select x0 y0 x1 y1 [shift|cmd] [hold]   # a selection rectangle; hold keeps the button down until mouse-up (G7.4)
/// mouse-up / lock Node/Path   # releases a held box; toggles a node's viewport lock (G7.4)
/// simulate start|pause|stop|keep        # Simulate in the view (G7.5)
/// profile tab|output|record|stop|pause|editor|slowest   # the Profiler tab (G10): show it or Output, Record from the
///                             # running game (or the editor), stop, pause, profile the editor, select the slowest frame
/// profile save file.json      # writes the Profiler tab's frames (else the editor's own history) as a trace into --qa-out
/// wait-for profiled 120 [seconds]       # until the Profiler tab holds 120 frames
/// export open|close|select 2|add linux|add host|run|run-all|cancel   # File › Export (G5): the dialog, a preset, an export
/// export set demo true / export exclude Assets/Music/**   # an option of the selected preset; an exclude glob
/// wait-for exported [seconds]           # until no export runs
/// quit
/// </code>
/// </summary>
public sealed class EditorQaScript : IEditorAutomation
{
    private readonly List<string[]> _steps;
    private readonly string _outputDirectory;
    private int _index;
    private int _wait;
    private Func<EditorWorkspace, bool>? _waitFor;
    private double _waitForDeadline;
    private long _waitStart;
    private long _timingMark = System.Diagnostics.Stopwatch.GetTimestamp();
    private string? _pendingCapture;
    private Vector2 _mouse;
    private (Vector2 From, Vector2 To, MouseButton Button, int Frames, int Done)? _drag;

    private EditorQaScript(List<string[]> steps, string outputDirectory)
    {
        _steps = steps;
        _outputDirectory = outputDirectory;
        Directory.CreateDirectory(outputDirectory);
    }

    public static EditorQaScript Load(string path, string outputDirectory)
    {
        var steps = new List<string[]>();
        // QA_PROJECTS: a scratch folder for projects the script creates (<out>/projects, recreated each run).
        var projects = Path.Combine(outputDirectory, "projects");
        if (Directory.Exists(projects))
            Directory.Delete(projects, recursive: true);
        Directory.CreateDirectory(projects);
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Trim().Replace("QA_PROJECTS", projects, StringComparison.Ordinal);
            // A comment is "#" alone or "# …" at the start or after whitespace; "#element-id" arguments are not comments.
            var comment = line == "#" ? 0 : line.StartsWith("# ", StringComparison.Ordinal) ? 0 : line.IndexOf(" # ", StringComparison.Ordinal);
            if (comment >= 0)
                line = line[..comment].Trim();
            if (line.Length > 0)
                steps.Add(line.Split(' ', 2) is [var verb, var rest] ? [verb, .. rest.Split(' ', StringSplitOptions.RemoveEmptyEntries)] : [line]);
        }

        return new EditorQaScript(steps, outputDirectory);
    }

    public void OnFrame(EditorApp app, uint frame)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Workspace is not { } workspace)
            return;
        workspace.TrackKeyModifiers = true; // the script's modifier keys never reach the physical keyboard state
        if (_drag is { } drag)
        {
            StepDrag(app, drag);
            return;
        }

        if (_wait > 0)
        {
            _wait--;
            return;
        }

        if (_waitFor is { } condition)
        {
            if (!condition(workspace) && System.Diagnostics.Stopwatch.GetElapsedTime(_waitStart).TotalSeconds < _waitForDeadline)
                return;
            if (!condition(workspace))
                Log.Warning("[QA] wait-for timed out.");
            _waitFor = null;
        }

        if (_index >= _steps.Count)
        {
            app.Quit(ExitCode.Ok);
            return;
        }

        var step = _steps[_index++];
        try
        {
            Execute(app, workspace, step);
        }
        catch (Exception e) when (EditorCommands.IsRecoverable(e))
        {
            Log.Error($"[QA] Step {_index} '{string.Join(' ', step)}' failed: {e.Message}");
        }
    }

    private void Execute(EditorApp app, EditorWorkspace workspace, string[] step)
    {
        Console.WriteLine($"[QA] {string.Join(' ', step)}"); // stdout only: the editor's Output panel shows what the app logs
        var tree = app.Tree;
        switch (step[0])
        {
            case "wait":
                _wait = Int(step, 1, 1);
                break;
            case "move":
                _mouse = Point(workspace, step, 1);
                tree.PushInput(new InputEventMouseMotion { Position = Pointer(app, _mouse) });
                break;
            case "click":
                _mouse = Point(workspace, step, 1);
                var button = ButtonOf(step.Length > (step[1].StartsWith('#') ? 2 : 3) ? step[^1] : "left");
                tree.PushInput(new InputEventMouseMotion { Position = Pointer(app, _mouse) });
                tree.PushInput(new InputEventMouseButton { Button = button, Pressed = true, Position = Pointer(app, _mouse) });
                tree.PushInput(new InputEventMouseButton { Button = button, Pressed = false, Position = Pointer(app, _mouse) });
                break;
            case "drag":
                var from = new Vector2(Float(step, 1), Float(step, 2));
                var to = new Vector2(Float(step, 3), Float(step, 4));
                var dragButton = ButtonOf(step.Length > 5 ? step[5] : "left");
                _drag = (from, to, dragButton, step.Length > 6 ? Int(step, 6, 20) : 20, 0);
                _mouse = from;
                tree.PushInput(new InputEventMouseMotion { Position = Pointer(app, from) });
                tree.PushInput(new InputEventMouseButton { Button = dragButton, Pressed = true, Position = Pointer(app, from) });
                break;
            case "gizmo-drag":
                {
                    // gizmo-drag x|y|z|center dx dy [frames] [hold]: drags the selected node's handle by (dx, dy) points;
                    // "hold" keeps the button down until mouse-up (a capture shows the drag in progress).
                    var handle = GizmoPoint(workspace, step[1]);
                    var end = handle + new Vector2(Float(step, 2), Float(step, 3));
                    _holdDrag = step[^1] == "hold" ? MouseButton.Left : null;
                    _drag = (handle, end, MouseButton.Left, step.Length > 4 && step[4] != "hold" ? Int(step, 4, 20) : 20, 0);
                    _mouse = handle;
                    tree.PushInput(new InputEventMouseMotion { Position = Pointer(app, handle) });
                    tree.PushInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = Pointer(app, handle) });
                    break;
                }

            case "box-select":
                {
                    // box-select x0 y0 x1 y1 [shift|cmd] [hold]: a left drag from (x0, y0) to (x1, y1) layout points with the
                    // modifier held (shift adds, cmd toggles); "hold" keeps the button down until mouse-up.
                    var boxFrom = new Vector2(Float(step, 1), Float(step, 2));
                    var boxTo = new Vector2(Float(step, 3), Float(step, 4));
                    var options = step[5..];
                    _dragModifier = options.Contains("shift") ? Key.ShiftLeft
                        : options.Contains("cmd") ? OperatingSystem.IsMacOS() ? Key.SuperLeft : Key.ControlLeft
                        : null;
                    _holdDrag = options.Contains("hold") ? MouseButton.Left : null;
                    if (_dragModifier is { } modifier)
                        tree.PushInput(new InputEventKey { Key = modifier, Pressed = true });
                    _drag = (boxFrom, boxTo, MouseButton.Left, 20, 0);
                    _mouse = boxFrom;
                    tree.PushInput(new InputEventMouseMotion { Position = Pointer(app, boxFrom) });
                    tree.PushInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = Pointer(app, boxFrom) });
                    break;
                }

            case "mouse-up":
                if (_holdDrag is { } held)
                {
                    tree.PushInput(new InputEventMouseButton { Button = held, Pressed = false, Position = Pointer(app, _mouse) });
                    ReleaseDragModifier(tree);
                    _holdDrag = null;
                }

                break;
            case "simulate":
                // simulate start|pause|stop|keep (G7.5): starts without the rebuild question, pauses or resumes, stops, or
                // Keep Transforms.
                switch (step[1])
                {
                    case "start" when workspace.Session.Active is { } simulated:
                        workspace.Simulation.StartNow(simulated);
                        break;
                    case "pause":
                        workspace.Simulation.TogglePause();
                        break;
                    case "keep":
                        workspace.Simulation.KeepTransforms();
                        break;
                    default:
                        workspace.Simulation.Stop();
                        break;
                }

                Log.Info($"[QA] simulate {step[1]}: {(workspace.Simulation.IsActive ? workspace.Simulation.IsPaused ? "paused" : "running" : "stopped")}");
                break;
            case "lock":
                // lock Node/Path: toggles the node's viewport lock (the Scene panel's lock button).
                if (workspace.Session.Active is { } lockScene && lockScene.Root.GetNodeOrNull(string.Join(' ', step[1..])) is { } lockNode)
                    lockScene.SetLocked(lockNode, !EditorLock.IsLocked(lockNode));
                break;
            case "handle-drag":
                {
                    // handle-drag <index> dx dy [frames]: drags range handle <index> of the selection (G7.3) by (dx, dy) points.
                    if (workspace.Session.Active is not { } handleScene)
                        throw new ArgumentException("handle-drag needs an open scene.");
                    workspace.Viewport.CollectHandles(handleScene);
                    var index = (int)Float(step, 1);
                    var handles = workspace.Viewport.Handles;
                    if ((uint)index >= (uint)handles.Count)
                        throw new ArgumentException($"handle-drag: the selection has {handles.Count} handle(s).");
                    var view = workspace.Viewport.ViewPixels;
                    if (!handleScene.Camera.Project(handles[index].Position, view.X, view.Y, out var pixel))
                        throw new ArgumentException("handle-drag: the handle is behind the camera.");
                    var rect = workspace.Viewport.ViewRect;
                    var start = new Vector2(rect.X, rect.Y) + pixel / workspace.Viewport.ViewScale;
                    var end = start + new Vector2(Float(step, 2), Float(step, 3));
                    _drag = (start, end, MouseButton.Left, step.Length > 4 ? Int(step, 4, 20) : 20, 0);
                    _mouse = start;
                    tree.PushInput(new InputEventMouseMotion { Position = Pointer(app, start) });
                    tree.PushInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = Pointer(app, start) });
                    break;
                }

            case "wheel":
                tree.PushInput(new InputEventMouseWheel { Delta = new Vector2(0, Float(step, 1)) });
                break;
            case "key":
                PressKey(tree, step, press: true, release: true);
                break;
            case "hold":
                PressKey(tree, step, press: true, release: false);
                break;
            case "release":
                PressKey(tree, step, press: false, release: true);
                break;
            case "type":
                foreach (var c in string.Join(' ', step[1..]))
                    tree.PushInput(new InputEventText { Character = c });
                break;
            case "command":
                workspace.Commands.Execute(step[1]);
                break;
            case "open":
                {
                    var path = Path.GetFullPath(string.Join(' ', step[1..]));
                    if (FileKinds.Of(path, isDirectory: false) is FileKind.Video or FileKind.Timeline)
                        workspace.Commands.OpenAny(path);
                    else if (path.EndsWith(".rml", StringComparison.OrdinalIgnoreCase))
                        workspace.Session.OpenUiPreview(path);
                    else if (path.EndsWith(".mfsong", StringComparison.OrdinalIgnoreCase))
                        workspace.Session.OpenSong(path);
                    else
                        workspace.Session.Open(path);
                    break;
                }

            case "open-loading": // a scene through the loading window, as the FileSystem panel and File › Open do
                workspace.OpenSceneLoading(Path.GetFullPath(string.Join(' ', step[1..])));
                break;
            case "mode":
                workspace.SetMode(Enum.Parse<EditorMode>(step[1], ignoreCase: true));
                break;
            case "menu":
                if (int.TryParse(step[1], CultureInfo.InvariantCulture, out var item))
                    workspace.Popup.Choose(item);
                else
                    workspace.Popup.Choose(step[1]);
                break;
            case "pick":
                if (workspace.TreePicker.Visible)
                    workspace.TreePicker.SelectLabel(string.Join(' ', step[1..]));
                else
                    workspace.ListPicker.SelectLabel(string.Join(' ', step[1..]));
                break;
            case "favorite":
                if (!workspace.TreePicker.ToggleFavoriteLabel(string.Join(' ', step[1..])))
                    Log.Warning($"[QA] No row '{string.Join(' ', step[1..])}' in the tree picker.");
                break;
            case "search":
                if (workspace.TreePicker.Visible)
                    workspace.TreePicker.SetQuery(string.Join(' ', step[1..]));
                else
                    workspace.ListPicker.SetQuery(string.Join(' ', step[1..]));
                break;
            case "accept":
                if (workspace.TreePicker.Visible)
                    workspace.TreePicker.Accept();
                else if (workspace.ListPicker.Visible)
                    workspace.ListPicker.Accept();
                else if (workspace.FilePicker.Visible)
                    workspace.FilePicker.Accept();
                else if (workspace.Message.Current is { } message)
                    workspace.Message.Answer(message.DefaultButton);
                else if (workspace.ExportVideo.Visible)
                    workspace.ExportVideo.Export();
                break;
            case "cancel":
                if (workspace.SheetSlicer.Visible)
                    workspace.SheetSlicer.Cancel();
                else if (workspace.SignalDialog.Visible)
                    workspace.SignalDialog.Cancel();
                else if (workspace.NewProject.Visible)
                    workspace.NewProject.Cancel();
                else if (workspace.TreePicker.Visible)
                    workspace.TreePicker.Cancel();
                else if (workspace.ListPicker.Visible)
                    workspace.ListPicker.Cancel();
                else if (workspace.FilePicker.Visible)
                    workspace.FilePicker.Cancel();
                else if (workspace.Message.Current is { } message)
                    workspace.Message.Answer(message.CancelButton >= 0 ? message.CancelButton : message.Buttons.Count - 1);
                else if (workspace.UpdateDialog.Visible)
                    workspace.UpdateDialog.Close();
                else if (workspace.ExportVideo.Visible)
                    workspace.ExportVideo.Cancel();
                else
                    workspace.Popup.Close();
                break;
            case "capture":
                _pendingCapture = step.Length > 1 ? step[1] : $"frame{_index}";
                app.CaptureFrame();
                break;
            case "profile":
                Profile(workspace, step);
                break;
            case "log":
                Log.Info($"[QA] {string.Join(' ', step[1..])}");
                break;
            case "window-close":
                // What the window's close button / Cmd+Q produce: an SDL quit event through the real event queue.
                unsafe
                {
                    var quit = new Silk.NET.SDL.Event { Type = (uint)Silk.NET.SDL.EventType.Quit };
                    Silk.NET.SDL.SdlProvider.SDL.Value.PushEvent(&quit);
                }

                break;
            case "clear-output":
                workspace.Output.Clear();
                workspace.OutputPanel.Refresh();
                break;
            case "export":
                RunExportStep(workspace, step);
                break;
            case "crash-row":
                // G15: a played game's crash as the Output panel shows it (expanded), for screenshots.
                QaCrashSamples.AddCrashRow(workspace);
                break;
            case "crash-dialog":
                // G15: the editor's next-start crash dialog for a sample report with a recovery copy of the open scene.
                QaCrashSamples.ShowCrashDialog(workspace, _outputDirectory);
                break;
            case "inspect":
                // A resource file in the inspector (the FileSystem panel's double-click on an .mfres).
                workspace.Inspector.InspectResourceFile(Path.GetFullPath(string.Join(' ', step[1..])));
                break;
            case "inspector-action":
                {
                    // A row button by property name: inspector-action <property> <action> [element]
                    var rows = workspace.Inspector.Rows;
                    var index = -1;
                    for (var i = 0; i < rows.Count && index < 0; i++)
                        if (rows[i].Name == step[1])
                            index = i;
                    if (index < 0)
                        throw new ArgumentException($"No inspector row '{step[1]}'.");
                    workspace.Inspector.RunAction(index, step[2], step.Length > 3 ? (int)Float(step, 3) : 0);
                    break;
                }

            case "select":
                if (workspace.Session.Active is { } selectScene)
                    selectScene.Selection.Set(selectScene.Root.GetNode(string.Join(' ', step[1..])));
                break;
            case "res-menu":
                {
                    // res-menu <property> [res-save|res-unique|res-unique-deep|res-open|res-show]: opens the resource row's
                    // More menu (a capture shows it), and chooses an item when one is given.
                    var rows = workspace.Inspector.Rows;
                    var index = -1;
                    for (var i = 0; i < rows.Count && index < 0; i++)
                        if (rows[i].Name == step[1])
                            index = i;
                    if (index < 0)
                        throw new ArgumentException($"No inspector row '{step[1]}'.");
                    workspace.Inspector.RunAction(index, "res-more");
                    if (step.Length > 2)
                        workspace.Popup.Choose(step[2]);
                    break;
                }

            case "select-add":
                // Adds a node to the selection (it becomes the active one): select A, select-add B, select-add C.
                if (workspace.Session.Active is { } addScene)
                    addScene.Selection.Add(addScene.Root.GetNode(string.Join(' ', step[1..])));
                break;
            case "pivot":
                // pivot median|active|individual: the multi-node gizmo's pivot (as the toolbar button cycles it).
                workspace.Gizmo.Pivot = Enum.Parse<GizmoPivot>(step[1], ignoreCase: true);
                workspace.Toolbar.Refresh();
                break;
            case "state":
                if (workspace.Session.Active is { } active)
                {
                    var c = active.Camera;
                    Log.Info($"[QA] camera pivot {c.Pivot} distance {c.Distance:0.###} yaw {c.Yaw:0.#} pitch {c.Pitch:0.#}; " +
                             $"selection {active.Selection.Primary?.Name ?? "none"}; history {active.History.Position}/{active.History.Actions.Count}; " +
                             $"dirty {active.IsDirty}");
                }

                Log.Info($"[QA] tabs: {string.Join(", ", workspace.Session.Tabs.Select(t => t.Title))}");
                if (workspace.Loader.LastJob is { } job)
                    Log.Info($"[QA] last load '{job.Title}' {job.Duration.TotalSeconds:0.0} s, longest frame {job.LongestFrame.TotalMilliseconds:0} ms");
                break;
            case "wait-for" when step.Length > 2 && step[1] == "video-position":
                {
                    var position = Float(step, 2);
                    _waitFor = w => VideoPositionReached(w.Session.ActiveTab as Video.TimelineTab, position);
                    _waitForDeadline = step.Length > 3 ? Float(step, 3) : 120;
                    _waitStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    break;
                }

            case "wait-for" when step.Length > 2 && step[1] == "profiled":
                {
                    var frames = Int(step, 2, 1);
                    _waitFor = w => w.ProfilerPanel.Capture.Count >= frames;
                    _waitForDeadline = step.Length > 3 ? Float(step, 3) : 120;
                    _waitStart = System.Diagnostics.Stopwatch.GetTimestamp();
                    break;
                }

            case "wait-for":
                _waitFor = step[1] switch
                {
                    "project" => static w => w.Project.Root is not null && !w.Project.IsBuilding && w.Session.Active is not null && !w.Splash.Visible && !w.Loader.IsBusy &&
                                            !w.NewProject.Visible,
                    "idle" => static w => !w.Project.IsBuilding && !w.Play.IsBuilding,
                    "playing" => static w => w.Play.Service.Instances.Any(i => i.State == PlayInstanceState.Running && i.Frame >= 90),
                    "music" => static w => w.Play.Service.Instances.Any(i => i.Music.Length > 0), // a game reported its adaptive music
                    "stopped" => static w => !w.Play.IsPlaying,
                    "render" => static w => w.SongView.Renders.Count == 0,
                    "bake" => static w => w.SongView.Bakes.Count == 0,
                    "video-jobs" => static w => VideoJobsIdle(w),
                    "exported" => static w => !w.Export.IsRunning,
                    _ => throw new ArgumentException($"Unknown wait-for '{step[1]}'."),
                };
                _waitForDeadline = step.Length > 2 ? Float(step, 2) : 120;
                _waitStart = System.Diagnostics.Stopwatch.GetTimestamp();
                break;
            case "file-drag":
                {
                    var file = Path.Combine(workspace.Session.ProjectRoot ?? "", step[1]);
                    workspace.FileSystem.BeginDrag(file);
                    var target = Point(workspace, step, 2);
                    tree.PushInput(new InputEventMouseMotion { Position = Pointer(app, target) });
                    tree.PushInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = false, Position = Pointer(app, target) });
                    break;
                }

            case "delete-file":
                {
                    // delete-file <project path, the file name may end in *>: removes files and folders (a bake's stems) a step created
                    var pattern = Path.Combine(workspace.Session.ProjectRoot ?? "", string.Join(' ', step[1..]));
                    var directory = Path.GetDirectoryName(pattern)!;
                    if (Directory.Exists(directory))
                    {
                        foreach (var file in Directory.GetFiles(directory, Path.GetFileName(pattern)))
                            File.Delete(file);
                        foreach (var folder in Directory.GetDirectories(directory, Path.GetFileName(pattern)))
                            Directory.Delete(folder, recursive: true);
                    }
                    workspace.FileSystem.Rescan();
                    break;
                }

            case "fs-select":
                workspace.FileSystem.Select(Path.Combine(workspace.Session.ProjectRoot ?? "", string.Join(' ', step[1..])));
                break;
            case "anim-key":
                // anim-key <node path> <property>: the inspector's key button for that property (G1.6), at the playhead.
                if (workspace.Session.Active is { } keyed)
                    workspace.Animations.InsertPropertyKey(keyed.Root.GetNode(step[1]), step[2]);
                break;
            case "anim-scrub":
                // anim-scrub <seconds>: moves the Animation panel's playhead (the scene previews there).
                workspace.Animations.Scrub(Float(step, 1));
                break;
            case "set-node":
                // set-node <node path> <property> <value>: an inspector edit without undo (QA setup).
                if (workspace.Session.Active is { } setScene && setScene.Root.GetNode(step[1]) is { } setNode &&
                    Serialization.TypeRegistry.GetNearest(setNode.GetType())?.FindProperty(step[2]) is { } info)
                    info.SetValue(setNode, info.ValueType == typeof(System.Numerics.Vector3)
                        ? ParseVector3(step[3])
                        : Convert.ChangeType(step[3], info.ValueType, System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "tool-action":
                // tool-action <action> [value]: a click on the active viewport tool's dock (the Terrain tab's buttons).
                (workspace.Tools.Active ?? throw new ArgumentException("tool-action needs an active viewport tool."))
                    .OnDockAction(step[1], step.Length > 2 ? step[2] : null);
                break;
            case "tool-field":
                // tool-field <field> <value>: a committed edit of the active viewport tool's dock field.
                (workspace.Tools.Active ?? throw new ArgumentException("tool-field needs an active viewport tool."))
                    .OnDockField(step[1], step[2]);
                break;
            case "save-scene":
                {
                    // save-scene <project path>: Session.Save of the active scene there (no file picker); logs what the
                    // scene folder holds afterwards (a terrain's layer PNGs).
                    var scene = workspace.Session.Active ?? throw new ArgumentException("save-scene needs an open scene.");
                    var target = Path.Combine(workspace.Session.ProjectRoot ?? "", step[1]);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    workspace.Session.Save(scene, target);
                    var folder = Path.GetDirectoryName(target)!;
                    var stem = Path.GetFileNameWithoutExtension(target);
                    foreach (var entry in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
                        if (Path.GetRelativePath(folder, entry).StartsWith(stem, StringComparison.Ordinal))
                            Log.Info($"[QA] saved {Path.GetRelativePath(workspace.Session.ProjectRoot ?? "", entry)} ({new FileInfo(entry).Length} B)");
                    workspace.FileSystem.Rescan();
                    break;
                }

            case "world-move":
                // world-move <x> <y> <z>: the pointer over a world point of the 3D view.
                _mouse = WorldPoint(workspace, new Vector3(Float(step, 1), Float(step, 2), Float(step, 3)));
                tree.PushInput(new InputEventMouseMotion { Position = Pointer(app, _mouse) });
                break;
            case "world-drag":
                {
                    // world-drag <x0> <y0> <z0> <x1> <y1> <z1> [frames]: a left drag between two world points of the 3D view
                    // (a terrain brush stroke).
                    var start = WorldPoint(workspace, new Vector3(Float(step, 1), Float(step, 2), Float(step, 3)));
                    var finish = WorldPoint(workspace, new Vector3(Float(step, 4), Float(step, 5), Float(step, 6)));
                    _drag = (start, finish, MouseButton.Left, step.Length > 7 ? Int(step, 7, 20) : 20, 0);
                    _mouse = start;
                    tree.PushInput(new InputEventMouseMotion { Position = Pointer(app, start) });
                    tree.PushInput(new InputEventMouseButton { Button = MouseButton.Left, Pressed = true, Position = Pointer(app, start) });
                    break;
                }

            case "curve-point":
                // curve-point <index>: the curve tool's selected point (its tilt ring shows with Tilt Handles on), G13.
                workspace.Curves.SelectedPoint = (int)Float(step, 1);
                break;
            case "camera2d":
                // camera2d <x> <y> <zoom>: the active 2D tab's view centre (pixels) and zoom.
                if (workspace.Session.Active is { } scene2D)
                {
                    scene2D.Camera.Center2D = new Vector2(Float(step, 1), Float(step, 2));
                    scene2D.Camera.Zoom2D = Float(step, 3);
                }

                break;
            case "tilemap-pick":
                // tilemap-pick <source> <x,y …>: the TileMap palette's tiles (G2b): the brush the paint tools put down.
                workspace.TileMap.SelectTiles((int)Float(step, 1), step[2..].Select(Cell).ToArray());
                break;
            case "tileset-tile":
                // tileset-tile <source> <x,y> setup|select|collision: the TileSet tab on one tile, in that mode.
                workspace.ShowBottomTab(BottomDockTab.TileSet);
                workspace.TileMapPanel.SetMode(step[3] switch
                {
                    "select" => TileSetEditMode.Select,
                    "collision" => TileSetEditMode.Collision,
                    _ => TileSetEditMode.Setup,
                });
                workspace.TileMapPanel.SelectTile((int)Float(step, 1), Cell(step[2]));
                break;
            case "sheet-slicer":
                {
                    // sheet-slicer <image (project path)> <columns> <rows> [x,y …]: the Select Frames dialog (ADR 0224) on
                    // an image of the project, split into a grid with those cells picked in order (a capture shows it).
                    var image = step[1];
                    var texture = ResourceLoader.Load<Texture2D>(image);
                    workspace.SheetSlicer.Show(image, new Vector2I(texture.Width, texture.Height), "Select Frames — " + Path.GetFileName(image),
                        static (_, _) => { });
                    workspace.SheetSlicer.SetField("cols", (int)Float(step, 2));
                    workspace.SheetSlicer.SetField("rows", (int)Float(step, 3));
                    foreach (var cell in step[4..])
                    {
                        var comma = cell.IndexOf(',', StringComparison.Ordinal);
                        workspace.SheetSlicer.Model!.Toggle(new Vector2I(
                            int.Parse(cell.AsSpan(0, comma), NumberStyles.Integer, CultureInfo.InvariantCulture),
                            int.Parse(cell.AsSpan(comma + 1), NumberStyles.Integer, CultureInfo.InvariantCulture)));
                    }

                    workspace.SheetSlicer.SetField("cols", (int)Float(step, 2)); // re-renders with the picks
                    break;
                }

            case "inspector-header":
                // A custom inspector header button by its data-action (the sound designer's presets, Export .wav …).
                workspace.Inspector.RunHeaderAction(step[1]);
                break;
            case "inspector-section":
                // Opens or closes a section title: "Type/Title", or "nested:Type/Title" for a nested resource's group.
                workspace.Inspector.ToggleSection(string.Join(' ', step[1..]));
                break;
            case "inspector-set":
                {
                    // Commits a value to a row by property name, the last row with that name (a nested resource's):
                    // inspector-set <property> <value> (as typed in its field; bools, enum names, numbers).
                    var rows = workspace.Inspector.Rows;
                    var index = -1;
                    for (var i = rows.Count - 1; i >= 0 && index < 0; i--)
                        if (rows[i].Name == step[1])
                            index = i;
                    if (index < 0)
                        throw new ArgumentException($"No inspector row '{step[1]}'.");
                    workspace.Inspector.Commit(index, 9, string.Join(' ', step[2..]));
                    break;
                }
            case "edit-file":
                {
                    File.AppendAllText(Path.Combine(workspace.Session.ProjectRoot ?? "", step[1]), string.Join(' ', step[2..]) + "\n");
                    // The watcher reports the write after its 200 ms debounce. Wait that out, so the editor handles it now and
                    // not later against what the next steps change (an opened, edited resource would ask "File changed on
                    // disk", a prompt that then takes the next `cancel`).
                    var written = System.Diagnostics.Stopwatch.GetTimestamp();
                    _waitFor = _ => System.Diagnostics.Stopwatch.GetElapsedTime(written).TotalSeconds >= 1;
                    _waitForDeadline = 2;
                    _waitStart = written;
                    break;
                }
            case "replace-in-file":
                {
                    var file = Path.Combine(workspace.Session.ProjectRoot ?? "", step[1]);
                    var text = File.ReadAllText(file);
                    var old = step[2].Replace("\\s", " ", StringComparison.Ordinal);
                    var replacement = string.Join(' ', step[3..]).Replace("\\n", "\n", StringComparison.Ordinal);
                    if (!text.Contains(old, StringComparison.Ordinal))
                        Log.Warning($"[QA] '{old}' not found in {step[1]}.");
                    File.WriteAllText(file, text.Replace(old, replacement, StringComparison.Ordinal));
                    break;
                }

            case "set":
                {
                    var id = step[1].TrimStart('#');
                    var value = string.Join(' ', step[2..]);
                    var found = false;
                    foreach (var layer in (ReadOnlySpan<UiLayer>)[workspace.DialogLayer, workspace.ProjectLayer, workspace.PanelLayer])
                        foreach (var document in layer.Documents)
                            if (!found && document.Visible && document.IsLoaded && document.Document.GetElementById(id) is { IsNull: false } field)
                            {
                                field.SetValue(value);
                                found = true;
                            }

                    if (!found)
                        Log.Warning($"[QA] No visible field #{id}.");
                    break;
                }

            case "add-node":
                if (workspace.Session.Active is { } addTo)
                {
                    // add-node <Type> [name] [parent path]: under the parent ("." the root), else under the selection.
                    var node = Serialization.TypeRegistry.CreateNode(step[1]);
                    node.Name = step.Length > 2 ? step[2] : step[1];
                    NewNodeDefaults.Apply(node);
                    addTo.AddNode(node, step.Length > 3 ? (step[3] == "." ? addTo.Root : addTo.Root.GetNode(string.Join(' ', step[3..]))) : null);
                }

                break;
            case "recent-project":
                {
                    var folder = Path.GetFullPath(step[1]);
                    if (!File.Exists(Path.Combine(folder, ProjectSettings.FileName)))
                        new ProjectSettings { Name = step[2] }.Save(Directory.CreateDirectory(folder).FullName);
                    var hours = step.Length > 3 ? Float(step, 3) : 0f;
                    workspace.RecentProjects.Add(new RecentProject(folder, step[2], DateTime.UtcNow.AddHours(-hours)));
                    if (workspace.ProjectManager.Visible)
                        workspace.ProjectManager.Open(); // re-reads the list
                    break;
                }

            case "open-project":
                workspace.Commands.OpenProject(Path.GetFullPath(string.Join(' ', step[1..])));
                break;
            case "camera":
                if (workspace.Session.Active is { } viewed)
                {
                    viewed.Camera.Pivot = new Vector3(Float(step, 1), Float(step, 2), Float(step, 3));
                    viewed.Camera.Distance = Float(step, 4);
                    viewed.Camera.Yaw = Float(step, 5);
                    viewed.Camera.Pitch = Float(step, 6);
                }

                break;
            case "collapse" or "expand":
                if (workspace.Session.Active?.Root.GetNodeOrNull(string.Join(' ', step[1..])) is { } row)
                {
                    workspace.SceneTree.Model.SetExpanded(row, step[0] == "expand");
                    workspace.SceneTree.Refresh();
                }
                else
                {
                    Log.Warning($"[QA] No node '{string.Join(' ', step[1..])}' in the active scene.");
                }

                break;
            case "remote":
                // remote on|off · remote pick <n> · remote toggle <node name> (the first visible row with that name)
                switch (step[1])
                {
                    case "on" or "off":
                        workspace.SceneTree.ShowRemote(step[1] == "on");
                        break;
                    case "pick":
                        workspace.SceneTree.PickRemote(int.Parse(step[2], CultureInfo.InvariantCulture));
                        break;
                    case "toggle":
                        var rows = workspace.SceneTree.Remote.Rows;
                        var name = string.Join(' ', step[2..]);
                        var index = -1;
                        for (var i = 0; i < rows.Count && index < 0; i++)
                            if (rows[i].Name == name)
                                index = i;
                        if (index < 0)
                            Log.Warning($"[QA] No remote row '{name}'.");
                        else
                            workspace.SceneTree.ToggleRemote(index);
                        break;
                }

                Log.Info($"[QA] remote {workspace.SceneTree.RemoteMode} rows {workspace.SceneTree.Remote.Rows.Count}/{workspace.SceneTree.Remote.NodeCount}");
                break;
            case "play-args":
                workspace.Play.PlayMain(step[1..]);
                break;
            case "new-project":
                workspace.NewProject.Location = step[1];
                workspace.NewProject.ProjectName = step[2];
                break;
            case "timing":
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                Log.Info($"[QA] timing {string.Join(' ', step[1..])}: {System.Diagnostics.Stopwatch.GetElapsedTime(_timingMark, now).TotalSeconds:0.00} s");
                _timingMark = now;
                break;
            case "view-resolution":
                workspace.Settings.ViewResolution = Enum.Parse<ViewResolution>(step[1], ignoreCase: true); // this run only (not saved)
                break;
            case "quit":
                app.Quit(ExitCode.Ok);
                break;
            case "video" when step.Length > 3 && step[1] == "set":
                SetVideoSetting(workspace, step[2], string.Join(' ', step[3..]));
                break;
            case "video" when step.Length > 1:
                Video(workspace, step);
                break;
            case "song":
                Song(workspace, step);
                break;
            case "update-preview":
                workspace.Updates.ShowPreview(PreviewUpdate(step[1]));
                break;
            default:
                Log.Warning($"[QA] Unknown step '{step[0]}'.");
                break;
        }
    }

    /// <summary>
    /// <c>wait-for video-jobs</c>: true when video mode runs no probe, import or export (a finished job counts until its
    /// result is applied).
    /// </summary>
    internal static bool VideoJobsIdle(EditorWorkspace workspace) =>
        workspace.VideoView.IsIdle && workspace.Session.Tabs.All(t => t is not Video.TimelineTab tab || (tab.ExportJob is null && MainframeEngine.Editor.Video.ClipTools.IsIdle(tab)));

    // video import|source|seek|select|timeline: video mode for QA and screenshots.
    private static void Video(EditorWorkspace workspace, string[] step)
    {
        var view = workspace.VideoView;
        var tab = workspace.Session.ActiveTab as Video.TimelineTab;
        var root = workspace.Session.ProjectRoot ?? "";
        switch (step[1])
        {
            case "import" when step.Length > 2 && workspace.VideoPanel.Pool is { } pool:
                view.ImportFiles([Path.GetFullPath(string.Join(' ', step[2..]))], Path.Combine(pool.RootFolder, "Media"), null);
                break;
            case "source" when step.Length > 2:
                view.ShowInSource(Path.GetFullPath(Path.Combine(root, string.Join(' ', step[2..]))));
                break;
            case "seek" when step.Length > 2 && tab is not null:
                tab.Seek(Float(step, 2));
                break;
            case "select" when step.Length > 3 && tab is not null:
                {
                    var track = tab.Timeline.Tracks.FirstOrDefault(t => t.Name == step[2]);
                    tab.View.Selection.Clear();
                    if (track is not null && MainframeEngine.Video.Timelines.TimelineLayout.ClipAt(tab.Timeline, track.Id, Float(step, 3)) is { } clip)
                        foreach (var member in tab.Timeline.LinkedWith(clip))
                            tab.View.Selection.Add(member.Id);
                    break;
                }

            case "fit" when step.Length > 2:
                {
                    var fit = (MainframeEngine.Video.Timelines.FrameFit)int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture);
                    var scale = step.Length > 3 ? Float(step, 3) / 100 : 1;
                    workspace.VideoPanel.SetTransform("Reframe", t => t with { Fit = fit, Scale = scale });
                    break;
                }

            case "export" when step.Length > 2:
                {
                    var index = MainframeEngine.Video.Timelines.Export.TimelineExportPresets.All.ToList().FindIndex(p => p.Id == step[2]);
                    workspace.Commands.Execute("video.export");
                    if (index >= 0 && workspace.ExportVideo.Visible)
                        workspace.ExportVideo.PresetIndex = index;
                    break;
                }

            case "reset" when root.Length > 0:
                // QA only: a clean Assets/Video and Exports in the project it runs on (the Demo), before and after.
                foreach (var folder in (string[])[Path.Combine(root, "Assets", "Video"), Path.Combine(root, "Exports")])
                    if (Directory.Exists(folder))
                        Directory.Delete(folder, recursive: true);
                workspace.VideoPanel.RefreshPool();
                break;
            case "timeline" when step.Length > 2 && workspace.VideoPanel.Pool is { } pool:
                {
                    var (w, h) = step[2] switch { "Landscape" => (1920, 1080), "Square" => (1080, 1080), _ => (1080, 1920) };
                    view.CreateTimeline(pool, step.Length > 3 ? string.Join(' ', step[3..]) : "Timeline",
                        new MainframeEngine.Video.Timelines.TimelineSettings(w, h, new MainframeEngine.Video.Timelines.FrameRate(30, 1)), null);
                    break;
                }

            default:
                Log.Warning($"[QA] Unknown video step '{string.Join(' ', step)}' (set, import, source, seek, select, timeline; video mode needs a project).");
                break;
        }
    }

    // export open|close|select <index>|add <platform>|run|run-all|cancel: File › Export (G5) for QA and screenshots.
    private static void RunExportStep(EditorWorkspace workspace, string[] step)
    {
        var dialog = workspace.ExportDialog;
        switch (step.Length > 1 ? step[1] : "")
        {
            case "open":
                dialog.Open();
                break;
            case "close":
                dialog.RequestClose();
                break;
            case "select" when step.Length > 2:
                dialog.Select(int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "add" when step.Length > 2 && step[2] == "host":
                dialog.AddPreset(ExportTargets.PlatformOf(ExportTargets.CurrentHost));
                break;
            case "add" when step.Length > 2 && ExportPreset.TryParsePlatform(step[2], out var platform):
                dialog.AddPreset(platform);
                break;
            case "set" when step.Length > 3 && dialog.Model is { } model:
                model.Set(dialog.Selected, step[2], string.Join(' ', step[3..]));
                break;
            case "exclude" when step.Length > 2 && dialog.Model is { } model:
                model.AddGlob(dialog.Selected, include: false, step[2]);
                break;
            case "run":
                dialog.StartExport(all: false);
                break;
            case "run-all":
                dialog.StartExport(all: true);
                break;
            case "cancel":
                workspace.Export.Cancel();
                break;
            default:
                throw new ArgumentException($"Unknown export step '{string.Join(' ', step)}' (open, close, select N, add windows|macos|linux|host, set key value, exclude glob, run, run-all, cancel).");
        }
    }

    /// <summary><c>wait-for video-position &lt;seconds&gt;</c>: true once <paramref name="tab"/>'s playhead is at or past <paramref name="seconds"/>.</summary>
    internal static bool VideoPositionReached(Video.TimelineTab? tab, double seconds) => tab is not null && tab.View.Playhead >= seconds;

    // video set <setting> <value>: changes a Video setting the way Editor Settings › Video does. A QA run has no settings
    // file, so the change lasts for the run only.
    private static void SetVideoSetting(EditorWorkspace workspace, string setting, string value)
    {
        var settings = workspace.Settings.Clone();
        switch (setting)
        {
            case "whisper-model":
                settings.VideoWhisperModel = value;
                break;
            case "ffmpeg":
                settings.VideoFfmpegPath = value;
                break;
            default:
                Log.Warning($"[QA] Unknown video setting '{setting}' (whisper-model, ffmpeg).");
                return;
        }

        workspace.ApplySettings(settings);
        Log.Info($"[QA] video {setting} = {value}");
    }

    // update-preview X.Y.Z: the update dialog as a check would show it (QA runs never touch the network).
    private static UpdateCheckResult PreviewUpdate(string version)
    {
        if (!ReleaseVersion.TryParse(version, out var v))
            throw new FormatException($"update-preview needs X.Y.Z, not '{version}'.");
        var release = new ReleaseInfo(v, "v" + v, "## What's Changed\n* Example release notes for the QA capture.\n* A second line.",
            new Uri($"https://github.com/Mainframe-Games/mainframe-engine/releases/tag/v{v}"), []);
        var asset = new ReleaseAsset(UpdatePlatform.AssetName(v, "osx-arm64"), new Uri("https://example.invalid/"), 0, new string('0', 64));
        return new UpdateCheckResult(UpdateCheckStatus.UpdateAvailable, release, asset);
    }

    // The modifier a box-select holds during its drag (released with the mouse button).
    private Key? _dragModifier;

    // A held drag's button (box-select … hold), released by mouse-up.
    private MouseButton? _holdDrag;

    private void ReleaseDragModifier(SceneTree tree)
    {
        if (_dragModifier is { } key)
            tree.PushInput(new InputEventKey { Key = key, Pressed = false });
        _dragModifier = null;
    }

    private void StepDrag(EditorApp app, (Vector2 From, Vector2 To, MouseButton Button, int Frames, int Done) drag)
    {
        var done = drag.Done + 1;
        var position = Vector2.Lerp(drag.From, drag.To, Math.Min(1f, done / (float)drag.Frames));
        app.Tree.PushInput(new InputEventMouseMotion { Position = Pointer(app, position), Relative = Pointer(app, position) - Pointer(app, _mouse) });
        _mouse = position;
        if (done >= drag.Frames)
        {
            _drag = null;
            if (_holdDrag is not null)
                return; // box-select … hold: the button stays down until mouse-up (a capture shows the rectangle)
            app.Tree.PushInput(new InputEventMouseButton { Button = drag.Button, Pressed = false, Position = Pointer(app, position) });
            ReleaseDragModifier(app.Tree);
            return;
        }

        _drag = drag with { Done = done };
    }

    private static void PressKey(SceneTree tree, string[] step, bool press, bool release)
    {
        if (!Enum.TryParse<Key>(step[1], ignoreCase: true, out var key))
            throw new ArgumentException($"Unknown key '{step[1]}'.");
        var modifiers = new List<Key>();
        foreach (var flag in step.Skip(2))
            modifiers.Add(flag switch
            {
                "cmd" or "ctrl" => OperatingSystem.IsMacOS() ? Key.SuperLeft : Key.ControlLeft,
                "shift" => Key.ShiftLeft,
                "alt" => Key.AltLeft,
                _ => throw new ArgumentException($"Unknown modifier '{flag}'."),
            });
        if (press)
        {
            foreach (var m in modifiers)
                tree.PushInput(new InputEventKey { Key = m, Pressed = true });
            tree.PushInput(new InputEventKey { Key = key, Pressed = true });
        }

        if (release)
        {
            tree.PushInput(new InputEventKey { Key = key, Pressed = false });
            for (var i = modifiers.Count - 1; i >= 0; i--)
                tree.PushInput(new InputEventKey { Key = modifiers[i], Pressed = false });
        }
    }

    /// <summary>
    /// A mouse-event position (OS window points) for <paramref name="point"/> in layout points. Scripts and element bounds
    /// work in layout points; the two differ when a fixed content scale (<c>--scale 2</c>) differs from the display's
    /// backing scale (a 1x display: the window is 3200 points wide for a 1600-point layout).
    /// </summary>
    internal static Vector2 Pointer(IEditorHost host, Vector2 point) => point / MathF.Max(0.01f, host.PointerScale);

    /// <summary>A point from "x y" (layout points) or "#id" (the centre of an element of any editor document).</summary>
    private static Vector2 Point(EditorWorkspace workspace, string[] step, int at)
    {
        if (step[at].StartsWith('#'))
        {
            var id = step[at][1..];
            foreach (var layer in (ReadOnlySpan<UiLayer>)[workspace.SplashLayer, workspace.DialogLayer, workspace.ProjectLayer, workspace.PanelLayer])
                foreach (var document in layer.Documents)
                {
                    if (!document.Visible || !document.IsLoaded || document.Document.GetElementById(id) is not { IsNull: false } element)
                        continue;
                    var b = element.Bounds;
                    var scale = MathF.Max(0.01f, workspace.Host.PixelScale);
                    return new Vector2(b.X + b.Width * 0.5f, b.Y + b.Height * 0.5f) / scale;
                }

            throw new ArgumentException($"No visible element #{id}.");
        }

        return new Vector2(Float(step, at), Float(step, at + 1));
    }

    /// <summary>Window point of a gizmo handle of the selection (70% along the axis; the centre for "center"), at the gizmo's pivot.</summary>
    // The window point (dp) over world point p of the active 3D tab.
    private static Vector2 WorldPoint(EditorWorkspace workspace, Vector3 p)
    {
        if (workspace.Session.Active is not { } scene)
            throw new ArgumentException("world-move and world-drag need an open 3D scene.");
        var view = workspace.Viewport.ViewPixels;
        scene.Camera.Apply(view);
        if (!scene.Camera.Project(p, view.X, view.Y, out var pixel))
            throw new ArgumentException($"{p} is behind the camera.");
        var rect = workspace.Viewport.ViewRect;
        return new Vector2(rect.X, rect.Y) + pixel / workspace.Viewport.ViewScale;
    }

    private static Vector2 GizmoPoint(EditorWorkspace workspace, string axisName)
    {
        if (workspace.Session.Active is not { } scene || !workspace.Viewport.TryGetGizmoPose(scene, out var origin, out var rotation))
            throw new ArgumentException("gizmo-drag needs a selected 3D node and a move, rotate or scale tool.");
        var gizmo = workspace.Gizmo;
        var view = workspace.Viewport.ViewPixels;
        var axes = gizmo.Axes(rotation);
        var length = TransformGizmo.SizePixels * gizmo.PixelScale * scene.Camera.WorldPerPixel(origin, view.Y);
        var target = axisName switch
        {
            "x" => origin + axes.X * length * 0.7f,
            "y" => origin + axes.Y * length * 0.7f,
            "z" => origin + axes.Z * length * 0.7f,
            _ => origin,
        };
        if (gizmo.Mode == GizmoMode.Rotate && axisName != "center")
        {
            var axis = axisName switch { "x" => axes.X, "y" => axes.Y, _ => axes.Z };
            var (u, _) = TransformGizmo.Perpendiculars(axis);
            target = origin + u * length;
        }

        scene.Camera.Project(target, view.X, view.Y, out var pixel);
        var rect = workspace.Viewport.ViewRect;
        return new Vector2(rect.X, rect.Y) + pixel / workspace.Viewport.ViewScale;
    }

    private static MouseButton ButtonOf(string name) => name switch
    {
        "right" => MouseButton.Right,
        "middle" => MouseButton.Middle,
        _ => MouseButton.Left,
    };

    // profile tab|output|record|stop|pause|editor|slowest · profile save <file> (G10).
    private void Profile(EditorWorkspace workspace, string[] step)
    {
        var panel = workspace.ProfilerPanel;
        switch (step.Length > 1 ? step[1] : "")
        {
            case "tab":
                workspace.ShowBottomTab(BottomDockTab.Profiler);
                break;
            case "output":
                workspace.ShowBottomTab(BottomDockTab.Output);
                break;
            case "record" when !panel.IsRecording:
            case "stop" when panel.IsRecording:
                panel.ToggleRecord();
                break;
            case "pause":
                panel.SetPaused(!panel.IsPaused);
                break;
            case "editor":
                panel.SelectEditorSource();
                break;
            case "slowest":
                panel.PickSlowest();
                break;
            case "save" when step.Length > 2:
                {
                    var path = Path.IsPathRooted(step[2]) ? step[2] : Path.Combine(_outputDirectory, step[2]);
                    if (panel.Capture.Count > 0)
                        panel.SaveTrace(path);
                    else
                        Profiler.SaveTraceAsync(path, title: "Mainframe Editor").Wait();
                    Log.Info($"[QA] profile saved {path}");
                    break;
                }

            case "record" or "stop":
                break;
            default:
                throw new ArgumentException("profile tab|output|record|stop|pause|editor|slowest|save <file>");
        }
    }

    private static float Float(string[] step, int at) => float.Parse(step[at], CultureInfo.InvariantCulture);

    // "x,y" as a cell.
    private static Vector2I Cell(string text)
    {
        var comma = text.IndexOf(',', StringComparison.Ordinal);
        return new Vector2I(int.Parse(text.AsSpan(0, comma), NumberStyles.Integer, CultureInfo.InvariantCulture),
            int.Parse(text.AsSpan(comma + 1), NumberStyles.Integer, CultureInfo.InvariantCulture));
    }

    private static int Int(string[] step, int at, int fallback) =>
        step.Length > at && int.TryParse(step[at], CultureInfo.InvariantCulture, out var value) ? value : fallback;

    public void OnFrameCaptured(EditorApp app, FrameCapture capture)
    {
        ArgumentNullException.ThrowIfNull(capture);
        var path = Path.Combine(_outputDirectory, (_pendingCapture ?? "capture") + ".png");
        capture.SavePng(path);
        Console.WriteLine($"[QA] Captured {path}"); // stdout only: later captures show a clean Output panel
    }

    public void OnClosing(EditorApp app)
    {
    }
    // song new <project path> · song demo (a one-bar clip with a few notes, one undo entry each) · song pane roll|mixer|none
    // [height] (the bottom pane, as P / X / Hide do; the height in dp as its splitter sets it; "song panel" is the old name) ·
    // song select <track> [clip] (indices; the clip opens in the piano roll) · song play · song stop · song render (wait-for render) · song save ·
    // song insert <track index|master> <built-in id> [param=value …] (added at the end of the chain, its window opened) ·
    // song fx-window <track index|master> <slot> · song fx-close · song browser on|off ·
    // song synth <track> [param=value …] (the wavetable synth on that track, its window open) · song synth-page osc|matrix|fx
    // [mod source 0–8] · song synth-preset <track> <name> · song synth-route <track> <source> <target> <amount> · song synth-fx <track> <built-in id> · song synth-close ·
    // song browser-toggle <section or group id> (collapses or opens it: songs, plugins, fx:<category>, vst, vsti) ·
    // song adaptive-demo (SongAdaptiveDemo on the song) · song adaptive on|off (Make Adaptive / Make Timeline Song) · song adaptive-tab
    // (the right panel's Adaptive tab, shown) · song section <name> <first bar> <bars> [loop] [then=<id>] [kind=transition|stinger] [start] ·
    // song marker <name> <bar> [exit] · song layer <track> <layer name> (made when missing) · song param <name> continuous <min> <max> |
    // labeled <A,B,…> · song audition <param> <value> · song adaptive-play [section id] · song stinger <id> · song bake (as Ctrl+B) ·
    // song curve <layer> <param> [cutoff] · song curve-select <index> (the Curves pane) · song rule-edit <index> (its popover) ·
    // song audition-mode live|baked
    private static void Song(EditorWorkspace workspace, string[] step)
    {
        if (step[1] == "new")
        {
            workspace.Commands.CreateSong(Path.Combine(workspace.Session.ProjectRoot ?? "", string.Join(' ', step[2..])));
            return;
        }

        if (workspace.Session.ActiveSong is not { } tab)
        {
            Log.Warning("[QA] 'song' needs an active song tab.");
            return;
        }

        var document = tab.Document;
        switch (step[1])
        {
            case "demo":
                {
                    var track = document.Song.Tracks[0];
                    var bar = document.Song.TicksPerBar;
                    var clip = document.AddMidiClip(track, 0, bar * 2);
                    var ppq = document.Song.Ppq;
                    int[] pitches = [60, 64, 67, 72, 71, 67, 64, 62];
                    var notes = new List<Music.MidiNote>();
                    for (var i = 0; i < pitches.Length; i++)
                        notes.Add(new Music.MidiNote { Pitch = pitches[i], Start = i * ppq, Length = ppq / 2, Velocity = 70 + i * 7 });
                    document.AddNotes(clip, notes);
                    document.SetLoop(true, 0, bar * 2);
                    tab.SelectClip(track, clip);
                    tab.SelectedNotes.AddRange(notes.GetRange(2, 3));
                    break;
                }

            case "select":
                {
                    var track = document.Song.Tracks[int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture)];
                    var clip = track.Clips[step.Length > 3 ? int.Parse(step[3], System.Globalization.CultureInfo.InvariantCulture) : 0];
                    tab.SelectClip(track, clip);
                    break;
                }

            case "insert":
                {
                    var track = step[2] == "master" ? null : document.Song.Tracks[int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture)];
                    var insert = document.AddBuiltinInsert(track, step[3]);
                    var values = new Dictionary<string, float>(StringComparer.Ordinal);
                    foreach (var pair in step[4..])
                    {
                        var eq = pair.IndexOf('=', StringComparison.Ordinal);
                        if (eq > 0)
                            values[pair[..eq]] = float.Parse(pair[(eq + 1)..], System.Globalization.CultureInfo.InvariantCulture);
                    }

                    if (values.Count > 0)
                        document.SetInsertParams(insert, values, "QA");
                    workspace.PluginWindow.Open(tab, track, insert);
                    break;
                }

            case "fx-window":
                {
                    var track = step[2] == "master" ? null : document.Song.Tracks[int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture)];
                    var inserts = track?.Inserts ?? document.Song.Master.Inserts;
                    workspace.PluginWindow.Open(tab, track, inserts[int.Parse(step[3], System.Globalization.CultureInfo.InvariantCulture)]);
                    break;
                }

            case "fx-close":
                workspace.PluginWindow.Close();
                break;
            case "browser":
                if ((step[2] == "on") != workspace.Layout.Settings.MusicShowBrowser)
                    workspace.Commands.Execute("music.browser");
                break;
            case "synth":
                {
                    // song synth <track> [param=value …]: the wavetable synth on that track, its window open.
                    var track = document.Song.Tracks[int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture)];
                    var patch = Music.SynthPatch.Init();
                    foreach (var pair in step[3..])
                    {
                        var eq = pair.IndexOf('=', StringComparison.Ordinal);
                        if (eq > 0)
                            patch.Params![pair[..eq]] = float.Parse(pair[(eq + 1)..], System.Globalization.CultureInfo.InvariantCulture);
                    }

                    document.SetTrackInstrument(track, Music.InstrumentDescriptor.Wavetable(patch));
                    tab.Player.Update(document);
                    workspace.SynthWindow.Open(tab, track);
                    break;
                }

            case "synth-page":
                // song synth-page <osc|matrix|fx> [mod source 0–8]
                workspace.SynthWindow.ShowPage(step[2]);
                if (step.Length > 3)
                    workspace.SynthWindow.SelectModSource(int.Parse(step[3], System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "synth-route":
                {
                    // song synth-route <track> <source> <target> <amount>: a modulation route on that track's synth.
                    var track = document.Song.Tracks[int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture)];
                    document.AddModRoute(track, new Music.SynthModRoute
                    {
                        Source = step[3],
                        Target = step[4],
                        Amount = float.Parse(step[5], System.Globalization.CultureInfo.InvariantCulture),
                    });
                    break;
                }

            case "synth-preset":
                {
                    // song synth-preset <track> <preset name…>: a factory or project preset on that track's synth.
                    var track = document.Song.Tracks[int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture)];
                    var name = string.Join(' ', step[3..]);
                    var entry = Music.SynthPresets.All(workspace.Session.ProjectRoot).Find(p => p.Name == name)
                        ?? throw new InvalidOperationException($"no synth preset {name}");
                    SynthWindow.LoadPreset(tab, track, entry);
                    break;
                }

            case "synth-fx":
                document.AddSynthFx(document.Song.Tracks[int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture)], step[3]);
                break;
            case "synth-close":
                workspace.SynthWindow.Close();
                break;
            case "adaptive-demo":
                Music.SongAdaptiveDemo.Build(document);
                tab.Player.Update(document);
                break;
            case "adaptive":
                if (step[2] == "on")
                    document.EnableAdaptive();
                else
                    document.DisableAdaptive();
                break;
            case "adaptive-tab":
                workspace.ShowMusicRightTab(adaptive: true);
                break;
            case "section":
                {
                    var bar = document.Song.TicksPerBar;
                    var first = (long.Parse(step[3], System.Globalization.CultureInfo.InvariantCulture) - 1) * bar;
                    var bars = long.Parse(step[4], System.Globalization.CultureInfo.InvariantCulture);
                    var kind = Audio.Music.MusicSectionKind.Section;
                    foreach (var option in step[5..])
                    {
                        if (option == "kind=transition")
                            kind = Audio.Music.MusicSectionKind.Transition;
                        else if (option == "kind=stinger")
                            kind = Audio.Music.MusicSectionKind.Stinger;
                    }

                    document.EnableAdaptive();
                    var section = document.AddSection(step[2], kind, first, first + bars * bar);
                    foreach (var option in step[5..])
                    {
                        if (option == "loop")
                            document.SetSectionLoop(section, true);
                        else if (option == "start")
                            document.SetStartSection(section.Id);
                        else if (option.StartsWith("then=", StringComparison.Ordinal))
                            document.SetSectionThen(section, option[5..]);
                    }

                    break;
                }

            case "marker":
                document.AddMarker(step[2], (long.Parse(step[3], System.Globalization.CultureInfo.InvariantCulture) - 1) * document.Song.TicksPerBar,
                    step.Length > 4 && step[4] == "exit");
                break;
            case "layer":
                {
                    var track = document.Song.Tracks[int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture)];
                    var name = string.Join(' ', step[3..]);
                    var adaptive = document.EnableAdaptive();
                    var layer = adaptive.Layers.Find(l => l.Name == name) ?? document.AddLayer(name);
                    document.SetTrackLayer(track, layer.Id);
                    break;
                }

            case "param":
                document.EnableAdaptive();
                document.AddParameter(step[3] == "labeled"
                    ? new Audio.Music.MusicParameterInfo { Name = step[2], Kind = Audio.Music.MusicParameterKind.Labeled, Labels = [.. step[4].Split(',')] }
                    : new Audio.Music.MusicParameterInfo
                    {
                        Name = step[2],
                        Kind = Audio.Music.MusicParameterKind.Continuous,
                        Min = float.Parse(step[4], System.Globalization.CultureInfo.InvariantCulture),
                        Max = float.Parse(step[5], System.Globalization.CultureInfo.InvariantCulture),
                    });
                break;
            case "audition":
                {
                    tab.SetAudition(step[2], float.Parse(step[3], System.Globalization.CultureInfo.InvariantCulture));
                    break;
                }

            case "adaptive-play":
                tab.Player.Update(document);
                if (tab.IsPlayingAdaptive)
                    tab.PlayAdaptive(fromPlayhead: false); // stops it
                tab.PlayAdaptive(fromPlayhead: false);
                break;
            case "stinger":
                tab.TriggerStinger(step[2]);
                break;
            case "curve":
                {
                    // song curve <layer name> <parameter> [cutoff]: a new curve on that layer, open in the Curves pane.
                    var adaptive = document.Song.Adaptive!;
                    var layer = adaptive.Layers.Find(l => l.Name == step[2])!;
                    var parameter = adaptive.FindParameter(step[3])!;
                    var target = step.Length > 4 && step[4] == "cutoff" ? Audio.Music.MusicCurveTarget.Cutoff : Audio.Music.MusicCurveTarget.Volume;
                    tab.SelectCurve(document.AddCurve(Music.SongCurves.NewCurve(layer.Id, target, parameter)));
                    workspace.SetMusicPane(Music.SongBottomPanel.Curves);
                    break;
                }

            case "curve-select":
                {
                    // song curve-select <index>: that curve of the song in the Curves pane.
                    tab.SelectCurve(document.Song.Adaptive!.Curves[int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture)]);
                    workspace.SetMusicPane(Music.SongBottomPanel.Curves);
                    break;
                }

            case "rule-edit":
                workspace.SongPanel.Adaptive.EditTransition(int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "audition-mode":
                tab.SetAuditionBaked(step[2] == "baked");
                break;
            case "bake":
                workspace.Commands.Execute("song.bake");
                break;
            case "browser-toggle":
                workspace.SongPanel.Browser.ToggleCollapsed(step[2]);
                break;
            case "pane" or "panel":
                workspace.SetMusicPane(step[2] switch
                {
                    "mixer" => Music.SongBottomPanel.Mixer,
                    "none" => Music.SongBottomPanel.None,
                    _ => Music.SongBottomPanel.PianoRoll,
                });
                if (step.Length > 3)
                    workspace.Layout.SetMusicPaneHeight(float.Parse(step[3], System.Globalization.CultureInfo.InvariantCulture));
                break;
            case "play":
                tab.Player.Play();
                break;
            case "stop":
                tab.Player.Stop();
                break;
            case "target":
                {
                    // song target <n>: the Adaptive tab's Target (0: the editor; n: the n-th running game's player of this song)
                    var n = int.Parse(step[2], System.Globalization.CultureInfo.InvariantCulture);
                    var targets = Music.GameMusicTarget.For(workspace.Play.Service, tab.Document.Song.Uid);
                    tab.SetGameTarget(n >= 1 && n <= targets.Count ? targets[n - 1] : null);
                    Log.Info($"[QA] song target {tab.GameTarget?.Label ?? "Editor"} ({targets.Count} game player(s))");
                    break;
                }

            case "render":
                workspace.Commands.Execute("song.render");
                break;
            case "save":
                workspace.Commands.Execute("file.save");
                break;
            default:
                Log.Warning($"[QA] Unknown song step '{step[1]}'.");
                break;
        }
    }

    private static System.Numerics.Vector3 ParseVector3(string text)
    {
        var parts = text.Split(',');
        return new System.Numerics.Vector3(
            float.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture),
            float.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture),
            float.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture));
    }
}
