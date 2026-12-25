using MainframeEngine.Studio;

namespace MainframeEngine.Tests.Studio;

/// <summary>
/// An in-process <see cref="IPluginHost"/> for tests: scripted encode results,
/// simulated crashes and timeouts, with the real client's stop/restart semantics (a failed request stops the host and
/// raises <see cref="Stopped"/>; the next request restarts it and raises <see cref="Restarted"/>).
/// </summary>
internal sealed class FakePluginHost : IPluginHost
{
    private bool _crashed;
    private int _pid = 1000;

    /// <summary>Performs an encode (default: copies the WAV bytes to the output, which is not a real Ogg file).</summary>
    public Func<string, string, int, PluginHostEncodeResult> EncodeHandler { get; set; } = static (wav, ogg, _) =>
    {
        File.Copy(wav, ogg, overwrite: true);
        return new PluginHostEncodeResult(0, 0, 2);
    };

    /// <summary>The next request behaves as if the helper crashed during it.</summary>
    public bool CrashOnNextRequest { get; set; }

    /// <summary>The next request behaves as if the helper missed its deadline.</summary>
    public bool TimeoutOnNextRequest { get; set; }

    public List<string> Requests { get; } = [];

    public int Starts { get; private set; }

    public bool IsRunning => Info is not null;

    public PluginHostInfo? Info { get; private set; }

    public event Action<PluginHostStop>? Stopped;

    public event Action<PluginHostInfo>? Restarted;

    public PluginHostInfo Start()
    {
        if (Info is not null)
            return Info;
        Starts++;
        Info = new PluginHostInfo(PluginHostProtocol.Version, "fake", PluginHostCapabilities.Encode | PluginHostCapabilities.Midi, ++_pid);
        if (_crashed)
        {
            _crashed = false;
            Restarted?.Invoke(Info);
        }

        return Info;
    }

    public void Ping(TimeSpan? timeout = null) => Request("ping");

    public PluginHostEncodeResult Encode(string wavPath, string oggPath, int quality, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        Request("encode");
        return EncodeHandler(wavPath, oggPath, quality);
    }

    public void Dispose()
    {
        Info = null;
    }

    // ── MIDI simulation: devices by id, events injected with editor-clock timestamps. ─────────────────────────────

    private readonly List<MidiInputDevice> _midiDevices = [];
    private readonly Queue<MidiInputEvent> _midiEvents = new();
    private IReadOnlyList<MidiInputDevice>? _midiChanged;

    /// <summary>The devices currently open.</summary>
    public HashSet<uint> OpenMidi { get; } = [];

    /// <summary>Adds (or replugs) a device: online, and announced like the helper's poll would.</summary>
    public uint PlugMidi(string name)
    {
        var index = _midiDevices.FindIndex(d => d.Name == name);
        if (index < 0)
        {
            _midiDevices.Add(new MidiInputDevice((uint)_midiDevices.Count + 1, name, true));
            index = _midiDevices.Count - 1;
        }
        else
        {
            _midiDevices[index] = _midiDevices[index] with { Online = true };
        }

        _midiChanged = [.. _midiDevices];
        return _midiDevices[index].Id;
    }

    /// <summary>Unplugs a device: offline and closed (as the helper does), announced.</summary>
    public void UnplugMidi(string name)
    {
        var index = _midiDevices.FindIndex(d => d.Name == name);
        _midiDevices[index] = _midiDevices[index] with { Online = false };
        OpenMidi.Remove(_midiDevices[index].Id);
        _midiChanged = [.. _midiDevices];
    }

    /// <summary>Queues a message from <paramref name="device"/> if it is open (as an open port would deliver it).</summary>
    public void SendMidi(uint device, long timestamp, byte status, byte data1, byte data2)
    {
        if (OpenMidi.Contains(device))
            _midiEvents.Enqueue(new MidiInputEvent(device, timestamp, status, data1, data2));
    }

    public IReadOnlyList<MidiInputDevice> ListMidiInputs()
    {
        Request("midiList");
        return [.. _midiDevices];
    }

    public void OpenMidiInput(uint device)
    {
        Request("midiOpen");
        if (_midiDevices.Find(d => d.Id == device) is not { Online: true })
            throw new PluginHostException($"MIDI device {device} is offline");
        OpenMidi.Add(device);
    }

    public void CloseMidiInput(uint device)
    {
        Request("midiClose");
        OpenMidi.Remove(device);
    }

    public bool TryTakeMidiEvent(out MidiInputEvent midiEvent) => _midiEvents.TryDequeue(out midiEvent);

    public bool TryTakeMidiDevices([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out IReadOnlyList<MidiInputDevice>? devices)
    {
        devices = _midiChanged;
        _midiChanged = null;
        return devices is not null;
    }

    private void Request(string what)
    {
        Start();
        Requests.Add(what);
        if (CrashOnNextRequest)
        {
            CrashOnNextRequest = false;
            Stop("Plugin host stopped (exit code 139)", what);
            throw new PluginHostException($"Plugin host stopped (exit code 139) during {what}.");
        }

        if (TimeoutOnNextRequest)
        {
            TimeoutOnNextRequest = false;
            Stop($"Plugin host did not answer {what} within 10 s", what);
            throw new PluginHostTimeoutException($"The plugin host did not answer {what} within 10 s.");
        }
    }

    private void Stop(string reason, string what)
    {
        Info = null;
        _crashed = true;
        Stopped?.Invoke(new PluginHostStop(reason, what));
    }
}
