using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Ecs;
using SoundFlow.Structs;

namespace MainframeEngine;

/// <summary>Which output <see cref="AudioServer.Create"/> uses.</summary>
public enum AudioDeviceMode
{
    /// <summary>The default playback device; the null device when there is none or it fails to open.</summary>
    Auto,

    /// <summary>The null device in real time (no sound, playback still advances).</summary>
    Null,

    /// <summary>The null device advanced only by <see cref="AudioServer.RenderNullDevice"/> (deterministic tests).</summary>
    NullManual,
}

/// <summary>Audio settings for <see cref="EngineOptions.Audio"/> and <see cref="AudioServer.Create"/>.</summary>
public struct AudioOptions()
{
    /// <summary>Creates the <see cref="AudioServer"/> at startup.</summary>
    public bool Enabled = true;

    public AudioDeviceMode Device = AudioDeviceMode.Auto;

    /// <summary>Mix rate requested from the device (miniaudio converts if the hardware differs).</summary>
    public int SampleRate = 48000;

    /// <summary>Device period: lower is less latency, higher is safer against dropouts.</summary>
    public int BufferMilliseconds = 10;

    /// <summary>Bus layout resource to load; missing or null uses <see cref="AudioBusLayout.CreateDefault"/>.</summary>
    public string? BusLayoutPath = AudioBusLayout.DefaultPath;

    /// <summary>Commands the game thread can have in flight to the audio thread before they wait for the next flush.</summary>
    public int CommandQueueCapacity = 4096;

    /// <summary><see cref="AudioServer.OccluderLayers"/>.</summary>
    public uint OccluderLayers = 0;

    /// <summary>Seed of the per-play pitch randomness (<see cref="AudioStream.PitchRandomness"/>); 0 = time-based (tests set it).</summary>
    internal uint RandomSeed = 0;
}

/// <summary>Counters for debug overlays and QA.</summary>
public readonly record struct AudioServerStats(
    int ActiveVoices,
    int TotalVoices,
    long Steals,
    long Rejected,
    int Underruns,
    int StreamErrors,
    long RenderedFrames,
    long Blocks,
    int PendingCommands,
    bool Faulted,
    long LateMusicTransitions = 0)
{
    /// <summary>Emitters that play without a voice, because they are not heard or others matter more.</summary>
    public int VirtualVoices { get; init; }

    /// <summary>How often a sound that played without a voice got one.</summary>
    public long Promotions { get; init; }

    /// <summary>Rays cast in the last frame for what is in the way of emitters (<see cref="AudioServer.OccluderLayers"/>).</summary>
    public int OcclusionRays { get; init; }

    /// <summary>Triangles around the listener that the reverb is worked out with (<see cref="AudioServer.Acoustics"/>).</summary>
    public int AcousticsTriangles { get; init; }
}

/// <summary>A playing (or finished) voice; invalid once the sound ends, is stopped or is stolen.</summary>
public readonly record struct AudioVoiceHandle(int Index, int Generation)
{
    public bool IsValid => Generation != 0;
}

/// <summary>
/// The audio server (one per process): owns the output device, the bus mixer, the voice pools and the command queue
/// to the audio thread. It plays the emitters of the tree's world; <see cref="PlayOneShot"/> plays a sound without one.
/// </summary>
/// <remarks>
/// <para><b>Threads.</b> Systems and game code run on the game thread and never touch SoundFlow: every change becomes a
/// small <see cref="AudioCommand"/> appended to a pending batch, and <see cref="Flush"/> (called by
/// <see cref="Process"/> once per frame, after the scene tree's transform sync) publishes the batch to the audio thread
/// through a lock-free single-producer/single-consumer ring. The audio thread (miniaudio's device callback, or the
/// null device) drains it before mixing each block and reports finished voices back through a second ring. Streamed
/// sounds are decoded by a third thread. Steady-state frames allocate nothing on the game or audio thread.</para>
/// <para><b>Startup never throws</b>: without a usable device (CI, servers, a missing native library) the server runs
/// on the null device, which keeps time but makes no sound.</para>
/// <para><b>Voices</b> are pooled per bus (<see cref="AudioBusInfo.MaxVoices"/>). A full pool takes the voice with the lowest
/// priority, then the quietest, then the oldest — never one with a higher priority than the new sound (which is then
/// dropped and counted in <see cref="AudioServerStats.Rejected"/>). An emitter without a voice plays on unheard, and is heard again from where it would be when it
/// matters most (<see cref="VirtualMode"/>).</para>
/// </remarks>
public sealed partial class AudioServer : IFrameServer
{
    private static int _soundFlowLogHooked;

    private readonly AudioOutput _output;
    private readonly AudioOptions _options;
    private readonly SpscRing<AudioCommand> _commands;
    private readonly SpscRing<AudioEvent> _events = new(1024);
    private readonly AudioMixRoot _root;
    private readonly AudioStreamer _streamer = new();
    private readonly List<AudioGraph> _retiring = [];
    private readonly EmitterVoicesAnywhere _emitters = new();
    private readonly EmitterVoices3D _emitters3D = new();
    private readonly EmitterVoices2D _emitters2D = new();

    private AudioGraph _graph;
    private AudioBus[] _buses = [];
    private VoiceSlot[] _slots = [];
    private AudioCommand[] _pending = new AudioCommand[256];
    private int _pendingCount;
    private bool _busesDirty = true;
    private long _sequence;
    private long _steals;
    private long _rejected;
    private bool _faultLogged;
    private bool _disposed;
    private uint _random;

    // Listener state (refreshed each Process).
    private Transform3D _listener3D = Transform3D.Identity;
    private Vector3 _listenerVelocity;
    private Vector2 _listener2D;
    private Transform2D _canvasTransform2D = Transform2D.Identity;
    private Vector2 _screenSize2D;
    private bool _listenerInitialized;
    private World? _listenerWorld;
    private Query? _listenerQuery;
    private Entity _listenerEntity; // null: heard from a camera
    private object? _listenerSource;

    private AudioServer(AudioOutput output, AudioBusLayout layout, SceneTree? tree, in AudioOptions options)
    {
        _output = output;
        _options = options;
        _random = options.RandomSeed != 0 ? options.RandomSeed : (uint)Environment.TickCount64 | 1u;
        Tree = tree;
        OccluderLayers = options.OccluderLayers;
        _commands = new SpscRing<AudioCommand>(Math.Max(64, options.CommandQueueCapacity));
        _root = new AudioMixRoot(output.Engine, output.Format, _commands, _events);
        _room = new RoomMix(output.Format.SampleRate);
        _graph = BuildGraph(layout);
        try
        {
            Enqueue(new AudioCommand { Type = AudioCommandType.SwapGraph, Ref = _graph });
            Flush();
            output.Start(_root);
        }
        catch
        {
            DisposeQuietly(_graph); // never started: nothing on the audio thread can be using it
            throw;
        }
    }

    /// <summary>
    /// Creates the server with the device chosen by <paramref name="options"/>. Never throws for device or layout
    /// problems: it logs them and falls back to the null device / the default layout.
    /// </summary>
    public static AudioServer Create(in AudioOptions options, SceneTree? tree = null)
    {
        HookSoundFlowLog();
        var layout = LoadLayout(options.BusLayoutPath);
        var sampleRate = Math.Clamp(options.SampleRate, 8000, 192_000);

        AudioOutput? output = null;
        string reason;
        switch (options.Device)
        {
            case AudioDeviceMode.NullManual:
                reason = "manual";
                break;
            case AudioDeviceMode.Null:
                reason = "audio device disabled";
                break;
            default:
                output = SoundFlowOutput.TryOpen(sampleRate, options.BufferMilliseconds, out var failure);
                reason = failure ?? string.Empty;
                break;
        }

        if (output is not null)
        {
            try
            {
                var server = new AudioServer(output, layout, tree, options);
                Log.Info($"[Audio] Output: {output.Name}, {sampleRate} Hz stereo, {server.TotalVoices} voices on {server._buses.Length} buses");
                return server;
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                reason = $"starting the device failed: {e.Message}";
                DisposeQuietly(output);
            }
        }

        var mode = options.Device == AudioDeviceMode.NullManual ? NullAudioMode.Manual : NullAudioMode.Realtime;
        if (options.Device == AudioDeviceMode.Auto)
            Log.Warning($"[Audio] No usable audio device ({reason}); using the null device (silent).");
        AudioServer nullServer;
        var nullOutput = new NullOutput(sampleRate, options.BufferMilliseconds, mode, reason);
        try
        {
            nullServer = new AudioServer(nullOutput, layout, tree, options);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // Last resort: a layout whose effects cannot be built. The default layout has none.
            Log.Error($"[Audio] Building the bus layout failed ({e.Message}); using the default layout.");
            DisposeQuietly(nullOutput);
            nullOutput = new NullOutput(sampleRate, options.BufferMilliseconds, mode, reason);
            nullServer = new AudioServer(nullOutput, AudioBusLayout.CreateDefault(), tree, options);
        }

        if (options.Device != AudioDeviceMode.NullManual)
            Log.Info($"[Audio] Output: {nullServer.DeviceName}, {sampleRate} Hz, {nullServer.TotalVoices} voices");
        return nullServer;
    }

    // ---------------------------------------------------------------------------------------------
    // Properties
    // ---------------------------------------------------------------------------------------------

    /// <summary>The tree whose <see cref="SceneTree.Paused"/> state pauses voices and whose cameras are the default listeners.</summary>
    public SceneTree? Tree { get; set; }

    /// <summary>Output device name ("Null device (…)" for the null device).</summary>
    public string DeviceName => _output.Name;

    public bool IsNullDevice => _output.IsNull;

    /// <summary>Mix sample rate in Hz.</summary>
    public int SampleRate => _output.Format.SampleRate;

    /// <summary>Buses in layout order; <see cref="Master"/> is first.</summary>
    public IReadOnlyList<AudioBus> Buses => _buses;

    public AudioBus Master => _buses[0];

    /// <summary>Voices across every bus pool.</summary>
    public int TotalVoices
    {
        get
        {
            var total = 0;
            foreach (var bus in _buses)
                total += bus.MaxVoices;
            return total;
        }
    }

    /// <summary>Speed of sound for doppler, in world units per second.</summary>
    public float SpeedOfSound { get; set; } = 343f;

    /// <summary>Scales every doppler shift (0 disables doppler globally).</summary>
    public float DopplerScale { get; set; } = 1f;

    /// <summary>Godot's <c>audio/general/2d_panning_strength</c> (default 0.5): scales the pan of every <see cref="AudioEmitter2D"/>.</summary>
    public float PanningStrength2D { get; set; } = 0.5f;

    /// <summary>The root viewport's canvas transform this frame (the 2D view, for the pan of an <see cref="AudioEmitter2D"/>).</summary>
    public Transform2D CanvasTransform2D => _canvasTransform2D;

    /// <summary>The root viewport's visible size in canvas units this frame (Godot's visible rect).</summary>
    public Vector2 ScreenSize2D => _screenSize2D;

    /// <summary>The listener 3D sounds are heard from this frame (the <see cref="AudioListener"/>, else the active camera).</summary>
    public Transform3D Listener3D => _listener3D;

    /// <summary>The 2D listener position: the centre of the root viewport's view in canvas units.</summary>
    public Vector2 Listener2D => _listener2D;

    /// <summary>Delta time of the last <see cref="Process"/> (seconds).</summary>
    internal float FrameDelta { get; private set; }

    /// <summary>Increments on every <see cref="Process"/>; the doppler tells by it whether a source was heard in the last frame.</summary>
    internal long FrameIndex { get; private set; }

    internal Vector3 ListenerVelocity => _listenerVelocity;

    /// <summary>Commands batched but not yet published to the audio thread (diagnostics, tests).</summary>
    internal int UnsentCommandCount => _pendingCount;

    /// <summary>Old graphs waiting for the audio thread to report them retired (diagnostics, tests).</summary>
    internal int RetiringGraphCount => _retiring.Count;

    public AudioServerStats Stats
    {
        get
        {
            var active = 0;
            var emitters = 0;
            foreach (ref readonly var slot in _slots.AsSpan())
            {
                if (slot.Active)
                    active++;
                if (slot.Owner is not null)
                    emitters++;
            }

            return new AudioServerStats(active, TotalVoices, _steals, _rejected, _root.Underruns, _streamer.Errors,
                _root.RenderedFrames, _root.Blocks, _commands.Count + _pendingCount, _root.Fault is not null, _lateMusicTransitions)
            {
                VirtualVoices = _emitters.Playing + _emitters3D.Playing + _emitters2D.Playing - emitters,
                Promotions = _promotions,
                OcclusionRays = _rays,
                AcousticsTriangles = _worker?.Triangles ?? 0,
            };
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Buses
    // ---------------------------------------------------------------------------------------------

    /// <summary>The bus named <paramref name="name"/>, or null.</summary>
    public AudioBus? GetBus(string name)
    {
        var index = FindBus(name);
        return index >= 0 ? _buses[index] : null;
    }

    internal int FindBus(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return -1;
        for (var i = 0; i < _buses.Length; i++)
        {
            if (string.Equals(_buses[i].Name, name, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }

    internal void OnBusChanged() => _busesDirty = true;

    /// <summary>
    /// A layout resource describing the buses as they are now (volume, mute, solo included; the player's
    /// <see cref="AudioBus.UserVolume"/> is not: it is a setting, not part of the mix).
    /// </summary>
    public AudioBusLayout GetBusLayout()
    {
        var layout = new AudioBusLayout { ResourceName = "Audio bus layout" };
        foreach (var bus in _buses)
        {
            layout.Buses.Add(new AudioBusInfo
            {
                Name = bus.Name,
                Send = bus.Index == 0 ? string.Empty : bus.Send,
                VolumeDb = bus.VolumeDb,
                Mute = bus.Mute,
                Solo = bus.Solo,
                MaxVoices = bus.MaxVoices,
                MusicVoices = bus.MusicVoicesSetting,
                Effects = [.. bus.Effects],
            });
        }

        return layout;
    }

    /// <summary>Saves <see cref="GetBusLayout"/> as a <c>.mfres</c> (default: the project's layout file); returns its UID.</summary>
    public string SaveBusLayout(string? path = null)
    {
        var target = path ?? _options.BusLayoutPath ?? AudioBusLayout.DefaultPath;
        var full = AssetDatabase.Current.ToAbsolutePath(target);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        return ResourceSaver.Save(GetBusLayout(), target);
    }

    /// <summary>
    /// Replaces the bus layout (an editor action). Every playing voice stops; the new graph
    /// is built here and swapped in on the audio thread at its next block.
    /// </summary>
    public void ApplyBusLayout(AudioBusLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (layout.Validate() is { } error)
            throw new ArgumentException($"Invalid bus layout: {error}", nameof(layout));

        for (var i = 0; i < _slots.Length; i++)
        {
            if (_slots[i].Active)
                Release(i, sendStop: false);
        }

        foreach (var voice in _graph.Voices)
        {
            if (voice.StreamChannel is { } channel)
            {
                channel.Request(null, 0, false, 0, 0);
                _streamer.Unregister(channel);
            }
        }

        ReleaseMusicForLayoutSwap();

        // Everything pending targeted the old graph. A graph whose swap never reached the audio thread (the ring was
        // full) was never used by it: dispose it now instead of waiting for a retirement that will not come.
        for (var i = 0; i < _pendingCount; i++)
        {
            if (_pending[i].Type == AudioCommandType.SwapGraph && _pending[i].Ref is AudioGraph unsent && !ReferenceEquals(unsent, _graph))
            {
                _retiring.Remove(unsent);
                DisposeQuietly(unsent);
            }
        }

        var previous = _graph;
        var published = true;
        for (var i = 0; i < _pendingCount; i++)
        {
            if (_pending[i].Type == AudioCommandType.SwapGraph && ReferenceEquals(_pending[i].Ref, previous))
                published = false;
        }

        _graph = BuildGraph(layout);
        _pendingCount = 0;
        if (published)
            _retiring.Add(previous); // disposed when the audio thread reports it retired
        else
            DisposeQuietly(previous); // the audio thread never saw it
        Enqueue(new AudioCommand { Type = AudioCommandType.SwapGraph, Ref = _graph });
        _streamer.Wake();
        Flush();
    }

    private AudioGraph BuildGraph(AudioBusLayout layout)
    {
        if (layout.Validate() is { } error)
        {
            Log.Error($"[Audio] Invalid bus layout ({error}); using the default layout.");
            layout = AudioBusLayout.CreateDefault();
        }

        var buses = new AudioBus[layout.Buses.Count];
        var firstVoice = 0;
        var firstMusic = 0;
        for (var i = 0; i < buses.Length; i++)
        {
            var info = layout.Buses[i];
            AudioBus? parent = null;
            if (i > 0)
            {
                for (var p = 0; p < i; p++)
                {
                    if (buses[p].Name == info.Send)
                        parent = buses[p];
                }
            }

            buses[i] = new AudioBus(this, i, info, parent, firstVoice, firstMusic);
            firstVoice += buses[i].VoiceSlots;
            firstMusic += info.ResolvedMusicVoices;
        }

        _buses = buses;
        _slots = new VoiceSlot[firstVoice];
        ResetOffers();
        _musicSlots = new MusicSlot[firstMusic];
        for (var i = 0; i < _musicSlots.Length; i++)
            _musicSlots[i] = new MusicSlot();
        for (var i = 0; i < _slots.Length; i++)
            _slots[i].PendingParams = -1;
        Span<float> gains = stackalloc float[buses.Length];
        ComputeBusGains(gains);
        _busesDirty = false;
        return AudioGraph.Build(_output.Engine, _output.Format, layout, gains, _room);
    }

    private void ComputeBusGains(Span<float> gains)
    {
        var anySolo = false;
        foreach (var bus in _buses)
            anySolo |= bus.Solo;

        for (var i = 0; i < _buses.Length; i++)
        {
            var bus = _buses[i];
            var soloedAbove = false; // this bus or an ancestor is soloed
            for (var b = bus; b is not null; b = b.Parent)
                soloedAbove |= b.Solo;
            var soloedBelow = false; // a descendant is soloed (this bus must pass it through)
            foreach (var other in _buses)
            {
                if (other.Solo && !ReferenceEquals(other, bus) && other.IsDescendantOf(bus))
                    soloedBelow = true;
            }

            var audible = !anySolo || soloedAbove || soloedBelow;
            var gain = bus.Mute || !audible ? 0f : AudioMath.DbToLinear(bus.VolumeDb) * bus.UserVolume * bus.UserVolume;
            bus.EffectiveGain = gain;
            bus.DirectAudible = !anySolo || soloedAbove;
            gains[i] = gain;
        }
    }

    private void UpdateBusGains()
    {
        if (!_busesDirty)
            return;
        _busesDirty = false;
        Span<float> gains = stackalloc float[_buses.Length];
        ComputeBusGains(gains);
        for (var i = 0; i < gains.Length; i++)
        {
            var command = new AudioCommand { Type = AudioCommandType.SetBusGain, Index = i };
            command.Params.Gain = gains[i];
            Enqueue(command);
            if (_buses[i].HasLowPass)
            {
                command = new AudioCommand { Type = AudioCommandType.SetBusLowPass, Index = i };
                command.Params.LowPassHz = AudioEffectLowPass.ModifierCutoff(_buses[i].LowPassHz, SampleRate);
                Enqueue(command);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Playback API
    // ---------------------------------------------------------------------------------------------

    /// <summary>A play was asked for a stream that loaded, whether or not a voice was free (<see cref="WatchRun"/>).</summary>
    internal event Action<AudioStream>? PlayStarted;

    /// <summary>
    /// Plays <paramref name="stream"/> once (UI clicks, impacts). With a <paramref name="position"/>
    /// it is positional (inverse attenuation, unit size 1, no max distance). Returns an invalid handle when the
    /// stream cannot load or every voice of the bus is busy with higher-priority sounds. It stands still while the tree is paused, unless <paramref name="whilePaused"/>.
    /// </summary>
    public AudioVoiceHandle PlayOneShot(AudioStream stream, string bus = "SFX", float volumeDb = 0f, float pitchScale = 1f,
        Vector3? position = null, int priority = 0, bool whilePaused = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        return PlayOneShot(stream, bus, volumeDb, pitchScale, position, priority, whilePaused, hit: null, from: default);
    }

    // hit: of an ImpactSound, null for one at full volume. from: what sounds, which is not in its own way.
    private AudioVoiceHandle PlayOneShot(AudioStream stream, string bus, float volumeDb, float pitchScale, Vector3? position, int priority, bool whilePaused, ImpactHit? hit, Entity from)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return stream.GetSource() is { } source ? PlayOneShot(stream, source, bus, volumeDb, pitchScale, position, priority, whilePaused, hit, from) : default;
    }

    private AudioVoiceHandle PlayOneShot(AudioStream stream, AudioSource source, string bus, float volumeDb, float pitchScale, Vector3? position, int priority, bool whilePaused, ImpactHit? hit,
        Entity from)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        PlayStarted?.Invoke(stream);
        var busIndex = FindBus(bus);
        if (busIndex < 0)
            busIndex = 0;

        var volume = AudioMath.DbToLinear(volumeDb);
        var pitch = float.IsNaN(pitchScale) ? 1f : Math.Clamp(pitchScale, 0.01f, 16f);
        var parameters = VoiceParams.Default;
        ComputeOneShot(volume, pitch, position, ref parameters);
        var wall = position is { } place && HasOccluders ? WallBefore(place, from) : default;
        wall.Apply(ref parameters, _listener3D, position ?? default);
        stream.GetLoopFrames(source, out var loopStart, out var loopEnd);
        var handle = Play(source, _buses[busIndex], priority, stream.Loop, loopStart, loopEnd, position.HasValue, parameters, whilePaused, stream.PitchRandomness, hit);
        if (!handle.IsValid)
            return handle;

        ref var slot = ref _slots[handle.Index];
        slot.OneShotVolume = volume;
        slot.OneShotWall = wall;
        slot.OneShotPitch = pitch;
        slot.OneShotPosition = position ?? default;
        return handle;
    }

    /// <summary>Stops a voice (short fade-out).</summary>
    public void Stop(AudioVoiceHandle handle)
    {
        if (IsCurrent(handle))
            Release(handle.Index, sendStop: true);
    }

    /// <summary>True while the voice plays (or is paused).</summary>
    public bool IsPlaying(AudioVoiceHandle handle) => IsCurrent(handle);

    /// <summary>Playback position of a voice in seconds (as of the last audio block); 0 when not playing.</summary>
    public double GetPlaybackPosition(AudioVoiceHandle handle)
    {
        if (!IsCurrent(handle))
            return 0;
        ref var slot = ref _slots[handle.Index];
        if (!_graph.Voices[handle.Index].TryGetPosition(handle.Generation, out var frames))
            return 0; // it starts with the next block
        return slot.Source is { SampleRate: > 0 } source ? frames / source.SampleRate : 0;
    }

    /// <summary>
    /// The ring of a voice playing an <see cref="AudioStreamGenerator"/> (Godot's <c>get_stream_playback</c>); null when
    /// the handle is stale or the voice plays something else. Keep it while the voice plays and push frames into it.
    /// </summary>
    public AudioStreamGeneratorPlayback? GetGeneratorPlayback(AudioVoiceHandle handle) =>
        IsCurrent(handle) && _slots[handle.Index].Source is AudioGeneratorSource generator ? generator.Playback : null;

    /// <summary>Moves a playing voice to <paramref name="seconds"/>.</summary>
    public void Seek(AudioVoiceHandle handle, double seconds)
    {
        if (!IsCurrent(handle))
            return;
        ref var slot = ref _slots[handle.Index];
        var source = slot.Source!;
        if (source is GranularProgram or ImpactProgram)
            return; // it has no places to go to
        var frame = Math.Max(0, seconds) * source.SampleRate;
        if (source.Frames > 0)
            frame = Math.Min(frame, source.Frames);
        if (source is AudioStreamSource streamSource)
        {
            // Streams restart decoding at the new position. A dedicated command (ignored once the voice has ended)
            // rather than a new play, so a seek racing the voice's natural end cannot resurrect it.
            var streamGeneration = RequestStream(handle.Index, ref slot, streamSource, frame);
            Enqueue(new AudioCommand
            {
                Type = AudioCommandType.RestartStream,
                Index = handle.Index,
                Generation = handle.Generation,
                StreamGeneration = streamGeneration,
                Frame = frame,
            });
            return;
        }

        Enqueue(new AudioCommand { Type = AudioCommandType.SeekVoice, Index = handle.Index, Generation = handle.Generation, Frame = frame });
    }

    /// <summary>Publishes the commands queued since the last flush to the audio thread (also done by <see cref="Process"/>).</summary>
    public void Flush()
    {
        SendParameters();
        if (_pendingCount == 0)
            return;
        // A batch is published whole or not at all (so related commands never straddle two audio blocks), unless it
        // is larger than the whole ring, which can then only go in pieces.
        if (_pendingCount <= _commands.Capacity && _commands.FreeSpace < _pendingCount)
            return;
        var sent = _commands.EnqueueBatch(_pending.AsSpan(0, _pendingCount));
        if (sent == _pendingCount)
        {
            _pendingCount = 0;
            _flushes++;
            for (var i = 0; i < _slots.Length; i++)
                _slots[i].PendingParams = -1;
            return;
        }

        // The ring is full (the audio thread is not keeping up, or the manual null device is not being rendered):
        // keep the rest, in order, for the next flush.
        Array.Copy(_pending, sent, _pending, 0, _pendingCount - sent);
        _pendingCount -= sent;
        for (var i = 0; i < _slots.Length; i++)
            _slots[i].PendingParams = -1;
        for (var i = 0; i < _pendingCount; i++)
        {
            if (_pending[i].Type == AudioCommandType.SetVoiceParams)
                _slots[_pending[i].Index].PendingParams = i;
        }
    }

    /// <summary>
    /// Blocks until every playing streamed voice has at least <paramref name="frames"/> frames decoded ahead (or its
    /// file fully decoded), or <paramref name="timeout"/> passes. For tests and tools driving the manual null device
    /// faster than real time; returns false on timeout.
    /// </summary>
    public bool WaitForStreams(int frames, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            var ready = true;
            for (var i = 0; i < _slots.Length && ready; i++)
            {
                ref var slot = ref _slots[i];
                if (!slot.Active || slot.Source is not AudioStreamSource source || _graph.Voices[i].StreamChannel is not { } channel)
                    continue;
                var buffered = channel.BufferedSamples(channel.RequestGeneration);
                ready = buffered < 0 || buffered >= (long)frames * source.Channels;
            }

            if (ready && MusicStreamsReady(frames))
                return true;
            if (DateTime.UtcNow >= deadline)
                return false;
            _streamer.Wake();
            Thread.Sleep(1);
        }
    }

    /// <summary>Manual null device only: renders <paramref name="frames"/> frames on this thread (optionally capturing the stereo mix).</summary>
    public void RenderNullDevice(int frames, Span<float> capture = default)
    {
        if (_output is not NullOutput nullOutput)
            throw new InvalidOperationException("RenderNullDevice needs AudioDeviceMode.NullManual.");
        Flush();
        nullOutput.Render(frames, capture);
    }

    /// <summary>Starts copying the master mix into <paramref name="tap"/> (gameplay recording, live mode).</summary>
    internal void BeginCapture(AudioCaptureTap tap) => _root.SetCaptureTap(tap);

    /// <summary>Stops the copy; blocks already in the tap stay there to be drained. One in-flight block may still arrive after this returns.</summary>
    internal void EndCapture() => _root.SetCaptureTap(null);

    // ---------------------------------------------------------------------------------------------
    // Frame
    // ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Once per frame (the scene tree calls it after transform sync): reports finished voices, applies pause, updates
    /// the listener, recomputes every playing voice's gain / pan / filter / pitch, and flushes the batch.
    /// </summary>
    public void Process(in GameTime gameTime)
    {
        if (_disposed)
            return;
        FrameIndex++;
        FrameDelta = (float)gameTime.DeltaTime;
        _clock += gameTime.DeltaTime;

        ReadMusicClocks();
        DrainEvents();
        UpdateListener((float)gameTime.DeltaTime);
        UpdateBusGains();

        var paused = Tree is { Paused: true } or { Studio.IsOpen: true }; // Studio is to be heard alone
        PlayImpacts();
        UpdateEmitters(paused);
        for (var i = 0; i < _slots.Length; i++)
        {
            ref var slot = ref _slots[i];
            if (!slot.Active)
            {
                if (slot.CloseStreamAtFrame != 0 && FrameIndex >= slot.CloseStreamAtFrame)
                {
                    slot.CloseStreamAtFrame = 0;
                    _graph.Voices[i].StreamChannel?.Request(null, 0, false, 0, 0);
                }

                continue;
            }

            var run = slot.Owner?.Active ?? (slot.WhilePaused || !paused);
            if (run == slot.Paused)
            {
                slot.Paused = !run;
                Enqueue(new AudioCommand
                {
                    Type = run ? AudioCommandType.ResumeVoice : AudioCommandType.PauseVoice,
                    Index = i,
                    Generation = slot.Generation,
                });
            }

            var parameters = slot.Owner?.Params ?? VoiceParams.Default;
            if (slot.Owner is null)
                ComputeOneShot(ref slot, ref parameters);
            if (slot.PitchVariation != 1f)
                parameters.Pitch = Math.Clamp(parameters.Pitch * slot.PitchVariation, 0.01f, 16f);
            SendParams(i, ref slot, parameters, force: false);
        }

        UpdateAcoustics();
        UpdateMusic((float)gameTime.DeltaTime);
        UpdateMeters();
        Flush();
        _streamer.Wake();

        if (_root.Fault is { } fault && !_faultLogged)
        {
            _faultLogged = true;
            Log.Error($"[Audio] The mixer stopped after an error on the audio thread: {fault}");
            // G15: the game plays on in silence; a non-fatal report says why (once per exception type).
            CrashReporter.ReportError(fault, CrashKind.AudioThread, "The audio mixer stopped after an error on the audio thread; the game kept running without sound.");
        }
    }

    // Entities with a sound (docs/audio/audio.md#emitters-as-entities).
    private void UpdateEmitters(bool paused)
    {
        var world = Tree?.WorldOrNull;
        BeginEmitters();
        _emitters.Update(this, world, paused);
        _emitters3D.Update(this, world, paused);
        HearThroughWalls();
        _emitters2D.Update(this, world, paused);
        ChooseVoices();
        world?.MusicPlayers.Update(this, paused);
    }

    private void ComputeOneShot(ref VoiceSlot slot, ref VoiceParams parameters)
    {
        ComputeOneShot(slot.OneShotVolume, slot.OneShotPitch, slot.Positional ? slot.OneShotPosition : null, ref parameters);
        slot.OneShotWall.Apply(ref parameters, _listener3D, slot.OneShotPosition);
    }

    // One-shots: volume and pitch, plus (when positioned) inverse attenuation with unit size 1 and full panning.
    private void ComputeOneShot(float volume, float pitch, Vector3? position, ref VoiceParams parameters)
    {
        parameters.Gain = volume;
        parameters.Pitch = pitch;
        if (position is not { } p)
            return;
        AudioMath.ProjectToListener(_listener3D, p, 1f, out var distance, out var pan);
        var attenuation = AudioMath.Attenuation(AttenuationModel.Inverse, distance, 1f, 0f);
        parameters.Gain *= attenuation;
        parameters.Room = AudioMath.RoomGain(attenuation);
        AudioMath.PanGains(pan, out parameters.PanLeft, out parameters.PanRight);
        parameters.Direction = AudioMath.DirectionTo(_listener3D, p, 1f);
    }

    private void SendParams(int index, ref VoiceSlot slot, VoiceParams parameters, bool force)
    {
        if (!_buses[slot.Bus].DirectAudible)
            parameters.Gain = 0f;
        PrepareSpatial(index, ref parameters);
        slot.Gain = parameters.Gain;
        if (!force && Close(slot.Last, parameters))
            return;
        slot.Last = parameters;

        var command = new AudioCommand
        {
            Type = AudioCommandType.SetVoiceParams,
            Index = index,
            Generation = slot.Generation,
            Params = parameters,
        };
        if (slot.PendingParams >= 0)
        {
            _pending[slot.PendingParams] = command; // latest wins: one params update per voice per batch
            return;
        }

        slot.PendingParams = _pendingCount;
        Enqueue(command);
    }

    private static bool Close(in VoiceParams a, in VoiceParams b) =>
        Math.Abs(a.Gain - b.Gain) < 1e-5f && Math.Abs(a.PanLeft - b.PanLeft) < 1e-5f && Math.Abs(a.PanRight - b.PanRight) < 1e-5f &&
        Math.Abs(a.LowPassHz - b.LowPassHz) < 0.5f && Math.Abs(a.Pitch - b.Pitch) < 1e-5f &&
        Vector3.DistanceSquared(a.Direction, b.Direction) < 1e-6f && Math.Abs(a.Room - b.Room) < 1e-3f;

    private void UpdateListener(float delta)
    {
        Transform3D listener;
        object? source = null;
        if (TryFindListener(out var entity, out listener))
        {
            _listenerInitialized &= entity == _listenerEntity;
            _listenerEntity = entity;
        }
        else if (Tree?.Root.ViewCamera is { } camera)
        {
            listener = camera.GlobalTransform;
            source = camera;
        }
        else
        {
            listener = Transform3D.Identity;
            _listenerInitialized = false;
        }

        // Velocity (doppler) only from consecutive positions of the same listener: switching listeners would
        // otherwise look like a teleport at enormous speed.
        if (!ReferenceEquals(source, _listenerSource))
        {
            _listenerSource = source;
            _listenerInitialized = false;
        }

        _listenerVelocity = _listenerInitialized && delta > 0f ? (listener.Origin - _listener3D.Origin) / delta : Vector3.Zero;
        _listener3D = listener;
        if (Tree?.Root is { } root)
        {
            _canvasTransform2D = root.CanvasTransform;
            _screenSize2D = root.GetVisibleRect().Size;
            _listener2D = _canvasTransform2D.AffineInverse().TransformPoint(_screenSize2D * 0.5f);
        }
        _listenerInitialized = true;
    }

    // The listener among the entities.
    private bool TryFindListener(out Entity found, out Transform3D place)
    {
        (found, place) = (default, Transform3D.Identity);
        if (Tree is not { } tree || tree.WorldOrNull is not { } world)
            return false;
        if (!ReferenceEquals(world, _listenerWorld))
            (_listenerWorld, _listenerQuery) = (world, world.Query<AudioListener, LocalTransform>());
        var best = int.MinValue;
        foreach (var chunk in _listenerQuery!)
        {
            var listeners = chunk.ReadColumn<AudioListener>();
            for (var i = 0; i < listeners.Length; i++)
            {
                var entity = chunk.Entities[i];
                if (!listeners[i].Enabled || (!found.IsNull && (listeners[i].Priority < best || (listeners[i].Priority == best && entity != _listenerEntity))))
                    continue;
                (found, best) = (entity, listeners[i].Priority);
                place = EntityPlace.Transform3D(chunk, i, tree.Root.World3D.OriginCell);
            }
        }

        return !found.IsNull;
    }

    private void UpdateMeters()
    {
        var buses = _graph.Buses;
        for (var i = 0; i < _buses.Length && i < buses.Length; i++)
        {
            _buses[i].Peak = buses[i].Fader.Peak;
            _buses[i].ActiveVoices = 0;
        }

        foreach (ref readonly var slot in _slots.AsSpan())
        {
            if (slot.Active)
                _buses[slot.Bus].ActiveVoices++;
        }
    }

    private void DrainEvents()
    {
        while (_events.TryDequeue(out var e))
        {
            switch (e.Type)
            {
                case AudioEventType.VoiceFinished:
                case AudioEventType.VoiceFailed:
                    // Only for the current graph: after a layout swap, old-graph events must not match new slots.
                    if (ReferenceEquals(e.Ref, _graph) && (uint)e.Index < (uint)_slots.Length && _slots[e.Index].Active &&
                        _slots[e.Index].Generation == e.Generation)
                    {
                        if (_slots[e.Index].Owner is { } owner)
                            owner.HasEnded = true;
                        Release(e.Index, sendStop: false);
                    }

                    break;
                case AudioEventType.GraphRetired:
                    if (e.Ref is AudioGraph graph && _retiring.Remove(graph))
                        graph.Dispose();
                    break;
                case >= AudioEventType.MusicSectionStarted:
                    OnMusicEvent(e);
                    break;
            }
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Voice allocation
    // ---------------------------------------------------------------------------------------------

    private AudioVoiceHandle Play(AudioSource source, AudioBus bus, int priority, bool loop, long loopStart, long loopEnd, bool positional, in VoiceParams initial,
        bool whilePaused, float pitchRandomness, ImpactHit? hit)
    {
        var index = AllocateVoice(bus, priority);
        if (index < 0)
        {
            _rejected++;
            return default;
        }

        return Begin(index, source, bus, owner: null, priority, startFrame: 0, loop, loopStart, loopEnd, positional, initial, whilePaused,
            NextPitchVariation(pitchRandomness), fadeIn: 0f, hit);
    }

    // On a free slot.
    private AudioVoiceHandle Begin(int index, AudioSource source, AudioBus bus, EmitterVoice? owner, int priority, double startFrame, bool loop, long loopStart, long loopEnd,
        bool positional, VoiceParams initial, bool whilePaused, float pitchVariation, float fadeIn, ImpactHit? hit = null)
    {
        if (source is AudioGeneratorTemplate generator)
            source = generator.CreatePlay(); // each play of a generator gets its own ring

        ref var slot = ref _slots[index];
        if (slot.CloseStreamAtFrame != 0 && source is not AudioStreamSource)
            _graph.Voices[index].StreamChannel?.Request(null, 0, false, 0, 0); // the previous sound's file: close it now
        slot.Generation++;
        slot.CloseStreamAtFrame = 0;
        if (slot.Generation == 0)
            slot.Generation = 1; // 0 means "invalid handle"
        slot.Active = true;
        slot.Paused = false;
        slot.Owner = owner;
        slot.Priority = priority;
        slot.Sequence = ++_sequence;
        slot.StartedAt = _clock;
        slot.Bus = bus.Index;
        slot.Source = source;
        slot.Positional = positional;
        slot.Loop = loop;
        slot.LoopStart = loopStart;
        slot.LoopEnd = loopEnd;
        slot.WhilePaused = whilePaused;
        slot.OneShotVolume = 1f;
        slot.OneShotPitch = 1f;
        slot.PitchVariation = pitchVariation;
        var seed = 0u;
        if (source is GranularProgram granular)
            seed = PrepareGranular(index, ref slot, granular);
        else if (source is ImpactProgram impact)
            seed = PrepareImpact(index, impact, ref hit);
        else if (source is SlideProgram scraped)
            seed = PrepareSlide(index, ref slot, scraped);

        if (slot.PitchVariation != 1f)
            initial.Pitch = Math.Clamp(initial.Pitch * slot.PitchVariation, 0.01f, 16f);
        if (!bus.DirectAudible)
            initial.Gain = 0f;
        PrepareSpatial(index, ref initial);
        slot.Gain = initial.Gain;
        slot.Last = initial;

        // Started while it may not run (e.g. the tree is paused): it starts paused, in the same command, before it sounds.
        slot.Paused = !(owner?.Active ?? (whilePaused || Tree is not { Paused: true }));
        StartVoice(index, ref slot, source, startFrame, initial, slot.Paused, seed, hit.GetValueOrDefault(), fadeIn);
        return new AudioVoiceHandle(index, slot.Generation);
    }

    // Per-play pitch randomness: 1 + r × (2u − 1), u uniform in [0, 1) from a game-thread xorshift32 (no allocation).
    private float NextPitchVariation(float randomness)
    {
        if (!(randomness > 0f))
            return 1f;
        _random = AudioRandom.Next(_random);
        return 1f + Math.Min(randomness, 1f) * (2f * AudioRandom.Unit(_random) - 1f);
    }

    // Streamed sources: asks the streaming thread to decode from startFrame; returns the stream generation.
    private int RequestStream(int index, ref VoiceSlot slot, AudioStreamSource source, double startFrame)
    {
        var voice = _graph.Voices[index];
        if (voice.StreamChannel is not { } channel)
        {
            channel = new AudioStreamChannel(index);
            voice.StreamChannel = channel; // published to the audio thread by the command that follows
        }

        if (!channel.Registered)
        {
            _streamer.Register(channel);
            channel.Registered = true;
        }

        var generation = channel.Request(source, (long)startFrame, slot.Loop, slot.LoopStart, slot.LoopEnd);
        _streamer.Wake();
        return generation;
    }

    private void StartVoice(int index, ref VoiceSlot slot, AudioSource source, double startFrame, in VoiceParams parameters,
        bool startPaused, uint seed, in ImpactHit hit, float fadeIn)
    {
        var streamGeneration = source is AudioStreamSource streamSource ? RequestStream(index, ref slot, streamSource, startFrame) : 0;

        if (slot.PendingParams >= 0)
        {
            _pending[slot.PendingParams].Type = AudioCommandType.None; // superseded by the play
            slot.PendingParams = -1;
        }

        Enqueue(new AudioCommand
        {
            Type = AudioCommandType.PlayVoice,
            Index = index,
            Generation = slot.Generation,
            StreamGeneration = streamGeneration,
            Ref = source,
            Frame = startFrame,
            Positional = slot.Positional,
            Loop = slot.Loop,
            LoopStart = slot.LoopStart,
            LoopEnd = slot.LoopEnd,
            Params = parameters,
            StartPaused = startPaused,
            Seed = seed,
            Hit = hit,
            FadeSeconds = fadeIn,
        });
    }

    private int AllocateVoice(AudioBus bus, int priority)
    {
        if (bus.MaxVoices == 0)
            return -1;
        var weakest = FindWeakest(bus);
        if (weakest < 0)
            return FindFree(bus);
        if (PriorityOf(_slots[weakest]) > priority)
            return -1;
        _steals++;
        Demote(weakest);
        return FindFree(bus);
    }

    /// <summary>Ends a voice on the game side: notifies its owner, frees the slot, and (optionally) tells the audio thread.</summary>
    private void Release(int index, bool sendStop, float fadeOut = 0f)
    {
        ref var slot = ref _slots[index];
        if (!slot.Active)
            return;
        var handle = new AudioVoiceHandle(index, slot.Generation);
        if (sendStop)
            Enqueue(new AudioCommand { Type = AudioCommandType.StopVoice, Index = index, Generation = slot.Generation, FadeSeconds = fadeOut });
        if (slot.PendingParams >= 0)
        {
            _pending[slot.PendingParams].Type = AudioCommandType.None;
            slot.PendingParams = -1;
        }

        var owner = slot.Owner;
        if (slot.Source is AudioStreamSource)
            slot.CloseStreamAtFrame = FrameIndex + (fadeOut > 0f ? 4 : 2); // after the stop fade; closes the file on the streaming thread
        slot.Active = false;
        slot.Paused = false;
        slot.Owner = null;
        slot.Source = null;
        slot.FreedSequence = ++_sequence;
        slot.SilentAt = sendStop ? _clock + FadeRoom : 0;

        if (owner is not null && owner.Handle == handle)
            owner.Handle = default;
    }

    /// <summary>The pitch last sent for a voice (tests: per-play randomness); 0 when it is not playing.</summary>
    internal float GetVoicePitch(AudioVoiceHandle handle) => IsCurrent(handle) ? _slots[handle.Index].Last.Pitch : 0f;

    internal bool IsCurrent(AudioVoiceHandle handle) =>
        handle.IsValid && (uint)handle.Index < (uint)_slots.Length && _slots[handle.Index].Active &&
        _slots[handle.Index].Generation == handle.Generation;

    private void Enqueue(in AudioCommand command)
    {
        if (_pendingCount == _pending.Length)
            Array.Resize(ref _pending, _pending.Length * 2); // rare: only when commands outpace the audio thread
        _pending[_pendingCount++] = command;
    }

    // ---------------------------------------------------------------------------------------------
    // Setup / teardown
    // ---------------------------------------------------------------------------------------------

    private static AudioBusLayout LoadLayout(string? path)
    {
        if (string.IsNullOrEmpty(path) || !ResourceLoader.Exists(path))
            return AudioBusLayout.CreateDefault();
        try
        {
            var layout = ResourceLoader.Load<AudioBusLayout>(path);
            if (layout.Validate() is { } error)
            {
                Log.Error($"[Audio] '{path}': {error}; using the default bus layout.");
                return AudioBusLayout.CreateDefault();
            }

            return layout;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Error($"[Audio] Cannot load the bus layout '{path}' ({e.Message}); using the default layout.");
            return AudioBusLayout.CreateDefault();
        }
    }

    private static void HookSoundFlowLog()
    {
        if (Interlocked.Exchange(ref _soundFlowLogHooked, 1) != 0)
            return;
        SoundFlow.Utils.Log.OnLog += static entry =>
        {
            switch (entry.Level)
            {
                case SoundFlow.Utils.LogLevel.Warning:
                    Log.Warning($"[SoundFlow] {entry.Message}");
                    break;
                case SoundFlow.Utils.LogLevel.Error:
                case SoundFlow.Utils.LogLevel.Critical:
                    Log.Error($"[SoundFlow] {entry.Message}");
                    break;
            }
        };
    }

    private static void DisposeQuietly(IDisposable disposable)
    {
        try
        {
            disposable.Dispose();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            Log.Warning($"[Audio] Cleanup failed: {e.Message}");
        }
    }

    /// <summary>Stops the device and the streaming thread, then releases every voice, mixer and decoder.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        for (var i = 0; i < _slots.Length; i++)
        {
            if (_slots[i].Active)
                Release(i, sendStop: false);
        }

        for (var i = _musicInstances.Count - 1; i >= 0; i--)
            _musicInstances[i].OnVoiceLost();
        _musicInstances.Clear();

        DisposeQuietly(_output); // no more audio callbacks after this (when it stopped)
        _streamer.Dispose();
        if (_output.Stopped)
        {
            DisposeQuietly(_graph);
            foreach (var graph in _retiring)
                DisposeQuietly(graph);
            DisposeSpatializers();
            DisposeAcoustics();
        }
        else
        {
            Log.Warning("[Audio] The audio thread did not stop; leaving its mixer graph to the garbage collector.");
        }

        _retiring.Clear();
    }

    private struct VoiceSlot
    {
        public int Generation;
        public bool Active;
        public bool Paused;
        public EmitterVoice? Owner;
        public int Priority;
        public long Sequence;
        public long FreedSequence;
        public double StartedAt; // on _clock
        public double SilentAt; // when the fade of a stopped one has surely ended
        public float Gain;
        public VoiceParams Last;
        public int PendingParams;
        public int Bus;
        public AudioSource? Source;
        public bool Positional;
        public bool Loop;
        public long LoopStart;
        public long LoopEnd;
        public bool WhilePaused;
        public float OneShotVolume;
        public float OneShotPitch;
        public float PitchVariation;
        public Vector3 OneShotPosition;
        public Wall OneShotWall; // as of its start
        public long CloseStreamAtFrame;
        public float[]? Parameters; // of a granular sound, as last set; kept for the slot's later ones
        public uint ParametersToSend; // a bit each
        public long ParametersSentAt; // the _flushes before which the last ones are pending
    }
}
